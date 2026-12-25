using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// L2 + L3: land has its own report sections; every other property keeps the five building sections.
[Collection(ApiCollection.Name)]
public class LandReportTests
{
    private const string Soil = "التربة وسطح الأرض";

    private static readonly string[] LandSections = { Soil, "الميول والمياه", "الحدود والعوائق", "الوصول والخدمات" };
    private static readonly string[] BuildingSections =
        { "الحالة الإنشائية", "الكهرباء", "السباكة", "العزل والرطوبة", "التشطيبات" };

    private readonly TafaqqadFactory _factory;
    public LandReportTests(TafaqqadFactory factory) => _factory = factory;

    private record Draft(User Client, HttpClient Engineer, string Url, Guid BookingId);

    /// An in-progress booking of this property type with a new draft report.
    private async Task<Draft> NewDraftAsync(PropertyType type)
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var engineerUser = await _factory.AddUserAsync(UserRole.Engineer, "Eng Land");
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.InProgress);

        await _factory.QueryAsync(async db =>
        {
            var engineer = new Engineer
            {
                Id = Guid.NewGuid(),
                UserId = engineerUser.Id,
                OfficeId = office.Id,
                Specialty = "Civil",
                SyndicateNo = "SYN-" + Guid.NewGuid().ToString("N")[..8]
            };
            db.Engineers.Add(engineer);
            await db.SaveChangesAsync();
            await db.Bookings.Where(b => b.Id == booking.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.EngineerId, engineer.Id));
            await db.Properties.Where(p => p.Id == booking.PropertyId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Type, type));
            return 0;
        });

        var http = _factory.CreateClientFor(engineerUser);
        var url = $"/api/engineer/inspections/{booking.Id}/report";
        (await http.PostAsync(url, null)).EnsureSuccessStatusCode();
        return new Draft(client, http, url, booking.Id);
    }

    private static List<JsonElement> SectionsOf(JsonElement report) =>
        report.GetProperty("sections").EnumerateArray().ToList();

    private static string[] NamesOf(JsonElement report) =>
        SectionsOf(report).Select(s => s.GetProperty("nameAr").GetString()!).ToArray();

    private Task<Guid> SectionIdAsync(string name) =>
        _factory.QueryAsync(db => db.SectionTypes.Where(t => t.NameAr == name).Select(t => t.Id).SingleAsync());

    private static async Task AssertUnknownSectionAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("UNKNOWN_SECTION", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Land_gets_its_own_sections_and_a_building_keeps_the_old_ones()
    {
        var land = await NewDraftAsync(PropertyType.Land);
        var landReport = await land.Engineer.GetFromJsonAsync<JsonElement>(land.Url);
        Assert.Equal(LandSections, NamesOf(landReport));
        Assert.Equal(100m, SectionsOf(landReport).Sum(s => s.GetProperty("weight").GetDecimal()));
        Assert.All(SectionsOf(landReport), s => Assert.Equal(4, s.GetProperty("items").GetArrayLength()));

        var villa = await NewDraftAsync(PropertyType.Villa);
        Assert.Equal(BuildingSections, NamesOf(await villa.Engineer.GetFromJsonAsync<JsonElement>(villa.Url)));
    }

    [Fact]
    public async Task Only_a_land_report_is_marked_as_land_and_carries_the_notice()
    {
        var land = await NewDraftAsync(PropertyType.Land);
        Assert.True((await land.Engineer.GetFromJsonAsync<JsonElement>(land.Url)).GetProperty("isLand").GetBoolean());

        var villa = await NewDraftAsync(PropertyType.Villa);
        Assert.False((await villa.Engineer.GetFromJsonAsync<JsonElement>(villa.Url)).GetProperty("isLand").GetBoolean());
        var view = await _factory.QueryAsync(db => ReportViewQuery.FindAsync(db, r => r.BookingId == villa.BookingId));
        Assert.NotNull(view);
        Assert.False(view.IsLand);
        Assert.Null(view.Notice);
    }

    [Fact]
    public async Task A_section_of_the_other_kind_is_refused()
    {
        var land = await NewDraftAsync(PropertyType.Land);
        var plumbing = await SectionIdAsync("السباكة");
        await AssertUnknownSectionAsync(await land.Engineer.PutAsJsonAsync(land.Url,
            new { sections = new[] { new { sectionTypeId = plumbing, rating = "Ok" } } }));
        await AssertUnknownSectionAsync(await land.Engineer.PutAsJsonAsync($"{land.Url}/sections/{plumbing}/items",
            new { name = "x", rating = "Ok" }));

        var flat = await NewDraftAsync(PropertyType.Apartment);
        var soil = await SectionIdAsync(Soil);
        await AssertUnknownSectionAsync(await flat.Engineer.PutAsJsonAsync($"{flat.Url}/sections/{soil}/items",
            new { name = "x", rating = "Ok" }));
    }

    [Fact]
    public async Task A_land_report_written_before_keeps_the_building_sections()
    {
        var land = await NewDraftAsync(PropertyType.Land);
        var structure = await SectionIdAsync("الحالة الإنشائية");
        await _factory.QueryAsync(async db =>
        {
            var reportId = await db.InspectionReports.Where(r => r.BookingId == land.BookingId).Select(r => r.Id).SingleAsync();
            db.ReportSections.Add(new ReportSection
            {
                Id = Guid.NewGuid(),
                ReportId = reportId,
                SectionTypeId = structure,
                Rating = SectionRating.Ok
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var report = await land.Engineer.GetFromJsonAsync<JsonElement>(land.Url);

        Assert.Equal(BuildingSections, NamesOf(report));
        Assert.Equal("Ok", SectionsOf(report)[0].GetProperty("rating").GetString());
    }

    [Fact]
    public async Task A_land_report_is_issued_scored_and_shown_with_its_four_sections()
    {
        var land = await NewDraftAsync(PropertyType.Land);
        var draft = await land.Engineer.GetFromJsonAsync<JsonElement>(land.Url);

        // Everything is fine except one item of the soil (weight 30), so the score is 70
        foreach (var section in SectionsOf(draft))
        {
            var isSoil = section.GetProperty("nameAr").GetString() == Soil;
            var itemsUrl = $"{land.Url}/sections/{section.GetProperty("sectionTypeId").GetGuid()}/items";
            foreach (var item in section.GetProperty("items").EnumerateArray())
            {
                var bad = isSoil && item.GetProperty("nameAr").GetString() == "ردم أو مخلفات";
                (await land.Engineer.PutAsJsonAsync(itemsUrl, new
                {
                    itemTypeId = item.GetProperty("itemTypeId").GetGuid(),
                    rating = bad ? "Bad" : "Ok",
                    notes = bad ? "ردم حديث على نصف القطعة" : null
                })).EnsureSuccessStatusCode();
            }
        }
        (await land.Engineer.PutAsJsonAsync(land.Url, new { summary = "ملخص" })).EnsureSuccessStatusCode();
        (await land.Engineer.PostAsync($"{land.Url}/issue", null)).EnsureSuccessStatusCode();

        var clientHttp = _factory.CreateClientFor(land.Client);
        var view = await clientHttp.GetFromJsonAsync<JsonElement>($"/api/client/bookings/{land.BookingId}/report");
        Assert.Equal(LandSections, NamesOf(view));
        Assert.Equal(70, view.GetProperty("overallScore").GetInt32());
        Assert.Equal("Bad", SectionsOf(view)[0].GetProperty("rating").GetString());
        Assert.True(view.GetProperty("isLand").GetBoolean());
        Assert.Equal(ReportSectionTypes.LandNotice, view.GetProperty("notice").GetString());

        var pdf = await clientHttp.GetAsync($"/api/reports/{view.GetProperty("id").GetGuid()}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
    }
}