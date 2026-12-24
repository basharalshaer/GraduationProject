using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// AD3: the admin reviews ad requests (list, details, image, approve, reject).
[Collection(ApiCollection.Name)]
public class AdminAdRequestTests : IDisposable
{
    private static int _ipCounter;
    private static readonly byte[] Png = AdTestData.Png;

    private readonly TafaqqadFactory _factory;
    private readonly List<string> _folders = new();     // image folders to remove after the test

    public AdminAdRequestTests(TafaqqadFactory factory) => _factory = factory;

    // The test saves real images under Uploads/, so remove them again
    public void Dispose() => _factory.DeleteImages(_folders);

    // Own IP per client: the global rate limit is counted per IP, so these tests never use up the shared one
    private static void UseOwnIp(HttpClient client)
    {
        var n = Interlocked.Increment(ref _ipCounter);
        client.DefaultRequestHeaders.Add(TafaqqadFactory.TestIpHeader, $"10.30.{n / 250}.{n % 250 + 1}");
    }

    private async Task<HttpClient> AdminHttpAsync()
    {
        var client = _factory.CreateClientFor(await _factory.GetAdminAsync());
        UseOwnIp(client);
        return client;
    }

    private async Task<AdRequest> AddRequestAsync(
        AdRequestStatus status = AdRequestStatus.Pending, string? company = null, bool withImage = true)
    {
        var request = await _factory.AddAdRequestAsync(status, company, withImage);
        _folders.Add(AdTestData.FolderOf(request));
        return request;
    }

    private static string ApproveUrl(AdRequest request) => $"/api/admin/ad-requests/{request.Id}/approve";

    private static async Task<string?> CodeOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    [Fact]
    public async Task Only_an_admin_can_use_the_ad_request_endpoints()
    {
        var request = await AddRequestAsync();
        var anonymous = _factory.CreateClient();
        UseOwnIp(anonymous);
        var client = _factory.CreateClientFor(await _factory.AddClientAsync());
        UseOwnIp(client);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/ad-requests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/ad-requests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/admin/ad-requests/{request.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/admin/ad-requests/{request.Id}/image")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync($"/api/admin/ad-requests/{request.Id}/reject", new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(ApproveUrl(request), new { })).StatusCode);
    }

    [Fact]
    public async Task The_list_puts_pending_first_filters_by_status_and_searches()
    {
        var token = "Tok" + Guid.NewGuid().ToString("N")[..10];
        await AddRequestAsync(AdRequestStatus.Rejected, company: $"{token} A");
        var pending = await AddRequestAsync(AdRequestStatus.Pending, company: $"{token} B");
        await AddRequestAsync(AdRequestStatus.Pending, company: $"{token} C");
        var admin = await AdminHttpAsync();

        using (var all = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/ad-requests?search={token}")))
        {
            Assert.Equal(3, all.RootElement.GetProperty("total").GetInt32());
            var items = all.RootElement.GetProperty("items");
            Assert.Equal("Pending", items[0].GetProperty("status").GetString());
            Assert.Equal("Pending", items[1].GetProperty("status").GetString());
            Assert.Equal("Rejected", items[2].GetProperty("status").GetString());
            Assert.Equal(pending.ReferenceNo, items[0].GetProperty("referenceNo").GetString());   // oldest pending first

            var counts = all.RootElement.GetProperty("counts");
            Assert.True(counts.GetProperty("Pending").GetInt32() >= 2);
            Assert.True(counts.TryGetProperty("Approved", out _));
            Assert.True(counts.TryGetProperty("Rejected", out _));
        }

        using (var rejected = JsonDocument.Parse(
                   await admin.GetStringAsync($"/api/admin/ad-requests?status=rejected&search={token}")))
            Assert.Equal(1, rejected.RootElement.GetProperty("total").GetInt32());

        var bad = await admin.GetAsync("/api/admin/ad-requests?status=Bogus");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("INVALID_STATUS", await CodeOf(bad));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/ad-requests?status=7")).StatusCode);
    }

    [Fact]
    public async Task Details_show_the_request_and_only_a_pending_one_can_be_reviewed()
    {
        var pending = await AddRequestAsync();
        var rejected = await AddRequestAsync(AdRequestStatus.Rejected);
        var admin = await AdminHttpAsync();

        using (var json = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/ad-requests/{pending.Id}")))
        {
            var root = json.RootElement;
            Assert.Equal(pending.ReferenceNo, root.GetProperty("referenceNo").GetString());
            Assert.Equal(pending.CompanyName, root.GetProperty("companyName").GetString());
            Assert.Equal("0791234567", root.GetProperty("phone").GetString());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("websiteUrl").ValueKind);
            Assert.True(root.GetProperty("canReview").GetBoolean());
        }

        using (var json = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/ad-requests/{rejected.Id}")))
            Assert.False(json.RootElement.GetProperty("canReview").GetBoolean());

        var missing = await admin.GetAsync($"/api/admin/ad-requests/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task The_image_is_served_to_the_admin_and_a_missing_file_is_a_404()
    {
        var request = await AddRequestAsync();
        var lost = await AddRequestAsync(withImage: false);
        var admin = await AdminHttpAsync();

        var response = await admin.GetAsync($"/api/admin/ad-requests/{request.Id}/image");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(Png, await response.Content.ReadAsByteArrayAsync());

        var missingFile = await admin.GetAsync($"/api/admin/ad-requests/{lost.Id}/image");
        Assert.Equal(HttpStatusCode.NotFound, missingFile.StatusCode);
        Assert.Equal("IMAGE_MISSING", await CodeOf(missingFile));

        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.GetAsync($"/api/admin/ad-requests/{Guid.NewGuid()}/image")).StatusCode);
    }

    [Fact]
    public async Task Rejecting_saves_the_reason_writes_an_audit_row_and_emails_the_company()
    {
        var request = await AddRequestAsync();
        var adminUser = await _factory.GetAdminAsync();
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync($"/api/admin/ad-requests/{request.Id}/reject",
            new { reason = "  The image is not clear  " });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
            Assert.True(json.RootElement.GetProperty("emailSent").GetBoolean());

        var saved = await _factory.QueryAsync(db => db.AdRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id));
        Assert.Equal(AdRequestStatus.Rejected, saved.Status);
        Assert.Equal("The image is not clear", saved.AdminNotes);
        Assert.Equal(adminUser.Id, saved.ReviewedByUserId);
        Assert.NotNull(saved.ReviewedAt);

        var audit = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "AdRequestRejected" && a.NewValue!.StartsWith(request.ReferenceNo)).ToListAsync());
        var row = Assert.Single(audit);
        Assert.Equal(adminUser.Id, row.ActorUserId);
        Assert.Equal($"{request.ReferenceNo}: The image is not clear", row.NewValue);

        var mail = Assert.Single(_factory.Emails.SentTo(request.Email));
        Assert.Contains("The image is not clear", mail.Body);
        Assert.Contains(request.ReferenceNo, mail.Body);
    }

    [Fact]
    public async Task A_request_that_is_not_pending_cannot_be_rejected()
    {
        var approved = await AddRequestAsync(AdRequestStatus.Approved);
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync($"/api/admin/ad-requests/{approved.Id}/reject", new { reason = "x" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("NOT_PENDING", await CodeOf(response));
        var saved = await _factory.QueryAsync(db => db.AdRequests.AsNoTracking().SingleAsync(r => r.Id == approved.Id));
        Assert.Equal(AdRequestStatus.Approved, saved.Status);
        Assert.Empty(_factory.Emails.SentTo(approved.Email));
    }

    [Fact]
    public async Task Rejecting_needs_a_reason_and_an_existing_request()
    {
        var request = await AddRequestAsync();
        var admin = await AdminHttpAsync();

        var empty = await admin.PostAsJsonAsync($"/api/admin/ad-requests/{request.Id}/reject", new { reason = "   " });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        var tooLong = await admin.PostAsJsonAsync($"/api/admin/ad-requests/{request.Id}/reject",
            new { reason = new string('x', 501) });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        var saved = await _factory.QueryAsync(db => db.AdRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id));
        Assert.Equal(AdRequestStatus.Pending, saved.Status);

        var missing = await admin.PostAsJsonAsync($"/api/admin/ad-requests/{Guid.NewGuid()}/reject", new { reason = "x" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Two_admins_rejecting_at_the_same_moment_succeed_only_once()
    {
        var request = await AddRequestAsync();
        var first = await AdminHttpAsync();
        var second = await AdminHttpAsync();

        var results = await Task.WhenAll(
            first.PostAsJsonAsync($"/api/admin/ad-requests/{request.Id}/reject", new { reason = "one" }),
            second.PostAsJsonAsync($"/api/admin/ad-requests/{request.Id}/reject", new { reason = "two" }));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        var audit = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .CountAsync(a => a.Action == "AdRequestRejected" && a.NewValue!.StartsWith(request.ReferenceNo)));
        Assert.Equal(1, audit);
        Assert.Single(_factory.Emails.SentTo(request.Email));
    }

    [Fact]
    public async Task Approving_creates_the_ad_with_its_sections_and_emails_the_company()
    {
        var request = await AddRequestAsync();
        var sections = (await _factory.SectionIdsAsync()).Take(2).ToList();
        var adminUser = await _factory.GetAdminAsync();
        var admin = await AdminHttpAsync();
        var lastDay = JordanClock.Today.AddDays(30);

        var response = await admin.PostAsJsonAsync(ApproveUrl(request),
            new { sectionTypeIds = sections, until = lastDay.ToString("yyyy-MM-dd") });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
            Assert.True(json.RootElement.GetProperty("emailSent").GetBoolean());

        var saved = await _factory.QueryAsync(db => db.AdRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id));
        Assert.Equal(AdRequestStatus.Approved, saved.Status);
        Assert.Equal(adminUser.Id, saved.ReviewedByUserId);
        Assert.NotNull(saved.ReviewedAt);
        Assert.Null(saved.AdminNotes);

        var ad = await _factory.QueryAsync(db => db.MaintenanceAds.AsNoTracking()
            .Include(a => a.Sections).SingleAsync(a => a.AdRequestId == request.Id));
        Assert.Equal(request.CompanyName, ad.CompanyName);
        Assert.Equal(request.Description, ad.Description);
        Assert.Equal(request.Phone, ad.Phone);
        Assert.Equal(request.ImagePath, ad.ImagePath);                      // the same file, not a copy
        Assert.True(ad.StartsAt > DateTime.UtcNow.AddMinutes(-1) && ad.StartsAt <= DateTime.UtcNow);
        Assert.Equal(JordanClock.StartOfDayUtc(lastDay.AddDays(1)), ad.EndsAt);   // runs through the whole last day
        Assert.Null(ad.DeactivatedAt);
        Assert.Equal(sections.OrderBy(x => x), ad.Sections.Select(s => s.SectionTypeId).OrderBy(x => x));

        var audit = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "AdApproved" && a.NewValue!.StartsWith(request.ReferenceNo)).ToListAsync());
        Assert.Equal(adminUser.Id, Assert.Single(audit).ActorUserId);

        var mail = Assert.Single(_factory.Emails.SentTo(request.Email));
        Assert.Contains(request.CompanyName, mail.Body);
        Assert.Contains(lastDay.ToString("yyyy-MM-dd"), mail.Body);
    }

    [Theory]
    [InlineData(0)]      // today is allowed: the ad runs until the end of today
    [InlineData(366)]    // the longest period
    public async Task The_first_and_the_last_allowed_end_days_are_accepted(int daysFromToday)
    {
        var request = await AddRequestAsync();
        var sections = (await _factory.SectionIdsAsync()).Take(1).ToList();
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync(ApproveUrl(request),
            new { sectionTypeIds = sections, until = AdTestData.LastDay(daysFromToday) });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_same_section_sent_twice_is_saved_once()
    {
        var request = await AddRequestAsync();
        var section = (await _factory.SectionIdsAsync()).First();
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync(ApproveUrl(request),
            new { sectionTypeIds = new[] { section, section }, until = AdTestData.LastDay(10) });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var count = await _factory.QueryAsync(db => db.MaintenanceAdSections.AsNoTracking()
            .CountAsync(s => s.Ad.AdRequestId == request.Id));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Approving_with_wrong_data_is_refused_and_changes_nothing()
    {
        var request = await AddRequestAsync();
        var section = (await _factory.SectionIdsAsync()).First();
        var admin = await AdminHttpAsync();

        async Task Check(object body, string? code)
        {
            var response = await admin.PostAsJsonAsync(ApproveUrl(request), body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            if (code is not null) Assert.Equal(code, await CodeOf(response));
        }

        await Check(new { sectionTypeIds = Array.Empty<Guid>(), until = AdTestData.LastDay(10) }, "SECTIONS_REQUIRED");
        await Check(new { until = AdTestData.LastDay(10) }, "SECTIONS_REQUIRED");
        await Check(new { sectionTypeIds = new[] { Guid.NewGuid() }, until = AdTestData.LastDay(10) }, "INVALID_SECTIONS");
        await Check(new { sectionTypeIds = new[] { section }, until = AdTestData.LastDay(-1) }, "INVALID_UNTIL");
        await Check(new { sectionTypeIds = new[] { section }, until = AdTestData.LastDay(367) }, "INVALID_UNTIL");
        await Check(new { sectionTypeIds = new[] { section } }, null);                     // no end day at all

        var saved = await _factory.QueryAsync(db => db.AdRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id));
        Assert.Equal(AdRequestStatus.Pending, saved.Status);
        Assert.False(await _factory.QueryAsync(db => db.MaintenanceAds.AnyAsync(a => a.AdRequestId == request.Id)));
        Assert.Empty(_factory.Emails.SentTo(request.Email));
    }

    [Fact]
    public async Task A_request_that_is_not_pending_cannot_be_approved_and_an_unknown_one_is_a_404()
    {
        var rejected = await AddRequestAsync(AdRequestStatus.Rejected);
        var section = (await _factory.SectionIdsAsync()).First();
        var admin = await AdminHttpAsync();
        var body = new { sectionTypeIds = new[] { section }, until = AdTestData.LastDay(10) };

        var response = await admin.PostAsJsonAsync(ApproveUrl(rejected), body);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("NOT_PENDING", await CodeOf(response));
        Assert.False(await _factory.QueryAsync(db => db.MaintenanceAds.AnyAsync(a => a.AdRequestId == rejected.Id)));

        var missing = await admin.PostAsJsonAsync($"/api/admin/ad-requests/{Guid.NewGuid()}/approve", body);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Two_admins_approving_at_the_same_moment_create_only_one_ad()
    {
        var request = await AddRequestAsync();
        var section = (await _factory.SectionIdsAsync()).First();
        var first = await AdminHttpAsync();
        var second = await AdminHttpAsync();
        var body = new { sectionTypeIds = new[] { section }, until = AdTestData.LastDay(10) };

        var results = await Task.WhenAll(
            first.PostAsJsonAsync(ApproveUrl(request), body),
            second.PostAsJsonAsync(ApproveUrl(request), body));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await _factory.QueryAsync(db => db.MaintenanceAds.CountAsync(a => a.AdRequestId == request.Id)));
        Assert.Single(_factory.Emails.SentTo(request.Email));
    }

    [Fact]
    public async Task An_approve_and_a_reject_at_the_same_moment_never_leave_a_rejected_request_with_an_ad()
    {
        var request = await AddRequestAsync();
        var section = (await _factory.SectionIdsAsync()).First();
        var first = await AdminHttpAsync();
        var second = await AdminHttpAsync();

        var results = await Task.WhenAll(
            first.PostAsJsonAsync(ApproveUrl(request),
                new { sectionTypeIds = new[] { section }, until = AdTestData.LastDay(10) }),
            second.PostAsJsonAsync($"/api/admin/ad-requests/{request.Id}/reject", new { reason = "no" }));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        var saved = await _factory.QueryAsync(db => db.AdRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id));
        var ads = await _factory.QueryAsync(db => db.MaintenanceAds.CountAsync(a => a.AdRequestId == request.Id));
        Assert.Equal(saved.Status == AdRequestStatus.Approved ? 1 : 0, ads);   // the ad exists only if it was approved
    }
}