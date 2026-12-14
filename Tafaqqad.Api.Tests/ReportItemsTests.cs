using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// Stage 1 of the checklist report: the seeded items, and the report API returning them next to each section.
[Collection(ApiCollection.Name)]
public class ReportItemsTests
{
    private readonly TafaqqadFactory _factory;

    public ReportItemsTests(TafaqqadFactory factory) => _factory = factory;

    /// An engineer with an in-progress booking and a new draft report (created through the API).
    private async Task<(HttpClient Engineer, string Url, Guid BookingId)> NewDraftAsync()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var engineerUser = await _factory.AddUserAsync(UserRole.Engineer, "Eng Test");
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.InProgress);

        await _factory.QueryAsync(async db =>
        {
            var engineer = new Engineer
            {
                Id = Guid.NewGuid(), UserId = engineerUser.Id, OfficeId = office.Id,
                Specialty = "Civil", SyndicateNo = "SYN-" + Guid.NewGuid().ToString("N")[..8]
            };
            db.Engineers.Add(engineer);
            await db.SaveChangesAsync();
            await db.Bookings.Where(b => b.Id == booking.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.EngineerId, engineer.Id));
            return 0;
        });

        var http = _factory.CreateClientFor(engineerUser);
        var url = $"/api/engineer/inspections/{booking.Id}/report";
        (await http.PostAsync(url, null)).EnsureSuccessStatusCode();
        return (http, url, booking.Id);
    }

    private static JsonElement Section(JsonElement report, string name) =>
        report.GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("nameAr").GetString() == name);

    [Fact]
    public async Task A_new_draft_lists_the_whole_checklist_unrated()
    {
        var (engineer, url, _) = await NewDraftAsync();

        var report = await engineer.GetFromJsonAsync<JsonElement>(url);

        var counts = report.GetProperty("sections").EnumerateArray()
            .ToDictionary(s => s.GetProperty("nameAr").GetString()!, s => s.GetProperty("items").GetArrayLength());
        Assert.Equal(4, counts["الحالة الإنشائية"]);
        Assert.Equal(5, counts["الكهرباء"]);
        Assert.Equal(4, counts["السباكة"]);
        Assert.Equal(4, counts["العزل والرطوبة"]);
        Assert.Equal(4, counts["التشطيبات"]);

        var first = Section(report, "الكهرباء").GetProperty("items")[0];
        Assert.Equal("اللوحة الرئيسية", first.GetProperty("nameAr").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("id").ValueKind);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("rating").ValueKind);
        Assert.False(first.GetProperty("isCustom").GetBoolean());
    }

    [Fact]
    public async Task Saved_items_extra_problems_and_their_photos_are_returned()
    {
        var (engineer, url, bookingId) = await NewDraftAsync();

        await _factory.QueryAsync(async db =>
        {
            var report = await db.InspectionReports.SingleAsync(r => r.BookingId == bookingId);
            var electricity = await db.SectionTypes.SingleAsync(t => t.NameAr == "الكهرباء");
            var sockets = await db.SectionItemTypes.SingleAsync(i => i.SectionTypeId == electricity.Id && i.NameAr == "المقابس والمفاتيح");
            var section = new ReportSection { Id = Guid.NewGuid(), ReportId = report.Id, SectionTypeId = electricity.Id, Rating = SectionRating.Bad };
            var saved = new ReportItem
            {
                Id = Guid.NewGuid(), ReportSectionId = section.Id, ItemTypeId = sockets.Id,
                Rating = ItemRating.NeedsMaintenance, Notes = "مقبس لا يعمل", CreatedAt = DateTime.UtcNow
            };
            var extra = new ReportItem
            {
                Id = Guid.NewGuid(), ReportSectionId = section.Id, CustomName = "سلك مكشوف",
                Rating = ItemRating.NotApplicable, CreatedAt = DateTime.UtcNow
            };
            db.ReportSections.Add(section);
            db.ReportItems.AddRange(saved, extra);
            db.ReportPhotos.Add(new ReportPhoto { Id = Guid.NewGuid(), ReportSectionId = section.Id, ReportItemId = saved.Id, FileUrl = "x.png" });
            await db.SaveChangesAsync();
            return 0;
        });

        var items = Section(await engineer.GetFromJsonAsync<JsonElement>(url), "الكهرباء").GetProperty("items").EnumerateArray().ToList();

        Assert.Equal(6, items.Count);                                     // 5 checklist items + 1 extra problem
        var socket = items.Single(i => i.GetProperty("nameAr").GetString() == "المقابس والمفاتيح");
        Assert.Equal("NeedsMaintenance", socket.GetProperty("rating").GetString());
        Assert.Equal("مقبس لا يعمل", socket.GetProperty("notes").GetString());
        Assert.Equal(1, socket.GetProperty("photos").GetArrayLength());
        Assert.Equal("سلك مكشوف", items[^1].GetProperty("nameAr").GetString());
        Assert.True(items[^1].GetProperty("isCustom").GetBoolean());
        Assert.Equal("NotApplicable", items[^1].GetProperty("rating").GetString());
    }

    [Fact]
    public async Task An_issued_report_written_before_the_checklist_has_no_items()
    {
        var (engineer, url, bookingId) = await NewDraftAsync();
        await _factory.QueryAsync(db => db.InspectionReports.Where(r => r.BookingId == bookingId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ReportStatus.Issued)));

        var report = await engineer.GetFromJsonAsync<JsonElement>(url);

        Assert.All(report.GetProperty("sections").EnumerateArray(), s => Assert.Equal(0, s.GetProperty("items").GetArrayLength()));
    }
}
