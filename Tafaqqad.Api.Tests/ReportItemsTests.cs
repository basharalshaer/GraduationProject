using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// The checklist report: the seeded items, saving them, their photos, and the rules for issuing.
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

    private static readonly byte[] Png =
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhWpRbwAAAABJRU5ErkJggg==");

    private static async Task<JsonElement> Json(HttpResponseMessage res) =>
        await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string?> Code(HttpResponseMessage res) => (await Json(res)).GetProperty("code").GetString();

    private static string ItemsUrl(string url, JsonElement section) =>
        $"{url}/sections/{section.GetProperty("sectionTypeId").GetGuid()}/items";

    private static JsonElement Item(JsonElement report, string section, string name) =>
        Section(report, section).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("nameAr").GetString() == name);

    /// Saves one checklist item and returns the whole report.
    private static async Task<JsonElement> Rate(HttpClient engineer, string url, JsonElement report, string section,
        string item, string? rating, string? notes = null)
    {
        var res = await engineer.PutAsJsonAsync(ItemsUrl(url, Section(report, section)),
            new { itemTypeId = Item(report, section, item).GetProperty("itemTypeId").GetGuid(), rating, notes });
        res.EnsureSuccessStatusCode();
        return await Json(res);
    }

    /// Rates every checklist item of the report with one rating.
    private static async Task<JsonElement> RateAll(HttpClient engineer, string url, JsonElement report, string rating)
    {
        var names = report.GetProperty("sections").EnumerateArray()
            .SelectMany(s => s.GetProperty("items").EnumerateArray()
                .Select(i => (Section: s.GetProperty("nameAr").GetString()!, Item: i.GetProperty("nameAr").GetString()!)))
            .ToList();
        foreach (var (section, item) in names)
            report = await Rate(engineer, url, report, section, item, rating);
        return report;
    }

    private static Task<HttpResponseMessage> Upload(HttpClient engineer, string url, JsonElement section, Guid? itemId)
    {
        var file = new ByteArrayContent(Png);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        var form = new MultipartFormDataContent { { file, "File", "a.png" } };
        if (itemId is not null) form.Add(new StringContent(itemId.ToString()!), "ItemId");
        return engineer.PostAsync($"{url}/sections/{section.GetProperty("sectionTypeId").GetGuid()}/photos", form);
    }

    private static List<string> Missing(JsonElement report) =>
        report.GetProperty("missing").EnumerateArray().Select(m => m.GetString()!).ToList();

    [Fact]
    public async Task The_section_rating_follows_its_items()
    {
        var (engineer, url, _) = await NewDraftAsync();
        var report = await engineer.GetFromJsonAsync<JsonElement>(url);
        const string plumbing = "السباكة";

        report = await Rate(engineer, url, report, plumbing, "تسريب المياه", "NotApplicable");
        Assert.Equal(JsonValueKind.Null, Section(report, plumbing).GetProperty("rating").ValueKind);   // others unrated
        Assert.Equal(JsonValueKind.Null, report.GetProperty("score").ValueKind);

        report = await Rate(engineer, url, report, plumbing, "ضغط المياه", "Ok");
        Assert.Equal("Ok", Section(report, plumbing).GetProperty("rating").GetString());

        report = await Rate(engineer, url, report, plumbing, "شبكة الصرف", "Bad", "انسداد");
        report = await Rate(engineer, url, report, plumbing, "ضغط المياه", "NeedsMaintenance", "ضغط ضعيف");
        Assert.Equal("Bad", Section(report, plumbing).GetProperty("rating").GetString());
        Assert.Equal("انسداد", Item(report, plumbing, "شبكة الصرف").GetProperty("notes").GetString());

        foreach (var name in new[] { "تسريب المياه", "ضغط المياه", "شبكة الصرف", "السخان والخزانات" })
            report = await Rate(engineer, url, report, plumbing, name, "NotApplicable");
        Assert.Equal("NotApplicable", Section(report, plumbing).GetProperty("rating").GetString());

        // Its rating can't be set directly any more
        var res = await engineer.PutAsJsonAsync(url, new
        {
            sections = new[] { new { sectionTypeId = Section(report, plumbing).GetProperty("sectionTypeId").GetGuid(), rating = "Ok" } }
        });
        Assert.Equal("SECTION_HAS_ITEMS", await Code(res));
    }

    [Fact]
    public async Task Extra_problems_and_item_photos_can_be_added_and_deleted()
    {
        var (engineer, url, _) = await NewDraftAsync();
        var report = await engineer.GetFromJsonAsync<JsonElement>(url);
        const string name = "الكهرباء";
        var items = ItemsUrl(url, Section(report, name));

        var added = await engineer.PutAsJsonAsync(items, new { name = "سلك مكشوف", rating = "Bad", notes = "خطر" });
        added.EnsureSuccessStatusCode();
        report = await Json(added);
        var itemId = Item(report, name, "سلك مكشوف").GetProperty("id").GetGuid();
        Assert.Equal("Bad", Section(report, name).GetProperty("rating").GetString());

        Assert.Equal("DUPLICATE_ITEM", await Code(await engineer.PutAsJsonAsync(items, new { name = "سلك مكشوف" })));
        Assert.Equal("NAME_REQUIRED", await Code(await engineer.PutAsJsonAsync(items, new { rating = "Ok" })));
        Assert.Equal("UNKNOWN_ITEM", await Code(await engineer.PutAsJsonAsync(items, new { itemTypeId = Guid.NewGuid() })));

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Created, (await Upload(engineer, url, Section(report, name), itemId)).StatusCode);
        Assert.Equal("TOO_MANY_PHOTOS", await Code(await Upload(engineer, url, Section(report, name), itemId)));
        Assert.Equal(HttpStatusCode.Created, (await Upload(engineer, url, Section(report, name), null)).StatusCode);
        report = await engineer.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(3, Item(report, name, "سلك مكشوف").GetProperty("photos").GetArrayLength());

        var deleted = await engineer.DeleteAsync($"{url}/items/{itemId}");
        deleted.EnsureSuccessStatusCode();
        report = await Json(deleted);
        Assert.Equal(5, Section(report, name).GetProperty("items").GetArrayLength());
        Assert.Equal(1, Section(report, name).GetProperty("photos").GetArrayLength());   // the section's own photo stays
        Assert.Equal(JsonValueKind.Null, Section(report, name).GetProperty("rating").ValueKind);
    }

    [Fact]
    public async Task A_checklist_report_is_issued_only_when_every_item_is_rated()
    {
        var (engineer, url, bookingId) = await NewDraftAsync();
        var report = await engineer.GetFromJsonAsync<JsonElement>(url);
        report = await Rate(engineer, url, report, "الكهرباء", "التأريض", "Bad");

        Assert.Contains("ITEM:الكهرباء/الإنارة", Missing(report));
        Assert.Contains("ITEM_NOTES:الكهرباء/التأريض", Missing(report));
        var refused = await engineer.PostAsync($"{url}/issue", null);
        Assert.Equal("REPORT_INCOMPLETE", await Code(refused));

        report = await RateAll(engineer, url, report, "Ok");
        foreach (var name in new[] { "تسريب المياه", "ضغط المياه", "شبكة الصرف", "السخان والخزانات" })
            report = await Rate(engineer, url, report, "السباكة", name, "NotApplicable");
        report = await Rate(engineer, url, report, "الكهرباء", "التأريض", "Bad", "لا يوجد تأريض");
        (await engineer.PutAsJsonAsync(url, new { summary = "ملخص" })).EnsureSuccessStatusCode();

        var issued = await engineer.PostAsync($"{url}/issue", null);
        issued.EnsureSuccessStatusCode();
        report = await Json(issued);

        // Weights 30/20/15/20/15 with plumbing (15) left out and electricity (20) bad: 65 of 85
        Assert.Equal(76, report.GetProperty("score").GetInt32());
        Assert.Equal("NotApplicable", Section(report, "السباكة").GetProperty("rating").GetString());
        var stored = await _factory.QueryAsync(db => db.ReportSections
            .Where(s => s.Report.BookingId == bookingId && s.Rating == SectionRating.Bad).CountAsync());
        Assert.Equal(1, stored);
        (await engineer.GetAsync($"/api/reports/{report.GetProperty("id").GetGuid()}/pdf")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task The_client_and_the_office_read_the_items_of_an_issued_report()
    {
        var (engineer, url, bookingId) = await NewDraftAsync();
        var report = await RateAll(engineer, url, await engineer.GetFromJsonAsync<JsonElement>(url), "Ok");
        report = await Rate(engineer, url, report, "الكهرباء", "التأريض", "Bad", "لا يوجد تأريض");
        var electricity = Section(report, "الكهرباء");
        var itemId = Item(report, "الكهرباء", "التأريض").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await Upload(engineer, url, electricity, itemId)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Upload(engineer, url, electricity, null)).StatusCode);
        (await engineer.PutAsJsonAsync(ItemsUrl(url, electricity), new { name = "سلك مكشوف", rating = "NeedsMaintenance", notes = "خلف الثلاجة" }))
            .EnsureSuccessStatusCode();
        (await engineer.PutAsJsonAsync(url, new { summary = "ملخص الفحص" })).EnsureSuccessStatusCode();
        (await engineer.PostAsync($"{url}/issue", null)).EnsureSuccessStatusCode();

        var (clientUser, ownerUser) = await _factory.QueryAsync(async db =>
        {
            var b = await db.Bookings.Include(x => x.Client).Include(x => x.Office).SingleAsync(x => x.Id == bookingId);
            return (b.Client, await db.Users.SingleAsync(u => u.Id == b.Office.OwnerUserId));
        });

        foreach (var (user, path) in new[]
        {
            (clientUser, $"/api/client/bookings/{bookingId}/report"),
            (ownerUser, $"/api/office/orders/{bookingId}/report")
        })
        {
            var view = await _factory.CreateClientFor(user).GetFromJsonAsync<JsonElement>(path);
            var items = Section(view, "الكهرباء").GetProperty("items").EnumerateArray().ToList();
            Assert.Equal(6, items.Count);
            Assert.Equal("لا يوجد تأريض", Item(view, "الكهرباء", "التأريض").GetProperty("notes").GetString());
            Assert.Equal(1, Item(view, "الكهرباء", "التأريض").GetProperty("photos").GetArrayLength());
            Assert.True(items[^1].GetProperty("isCustom").GetBoolean());
            Assert.Equal(2, Section(view, "الكهرباء").GetProperty("photos").GetArrayLength());
        }

        var id = (await engineer.GetFromJsonAsync<JsonElement>(url)).GetProperty("id").GetGuid();
        (await engineer.GetAsync($"/api/reports/{id}/pdf")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_report_with_nothing_applicable_cannot_be_issued()
    {
        var (engineer, url, _) = await NewDraftAsync();
        var report = await RateAll(engineer, url, await engineer.GetFromJsonAsync<JsonElement>(url), "NotApplicable");

        Assert.Equal(new[] { "NOTHING_APPLICABLE", "SUMMARY" }, Missing(report));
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
