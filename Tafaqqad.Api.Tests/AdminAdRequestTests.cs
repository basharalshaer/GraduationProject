using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// AD3: the admin reviews ad requests (list, details, image, reject).
[Collection(ApiCollection.Name)]
public class AdminAdRequestTests : IDisposable
{
    private static int _ipCounter;
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private readonly TafaqqadFactory _factory;
    private readonly List<string> _folders = new();     // image folders to remove after the test

    public AdminAdRequestTests(TafaqqadFactory factory) => _factory = factory;

    // The test saves real images under Uploads/, so remove them again
    public void Dispose()
    {
        using var scope = _factory.Services.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        foreach (var folder in _folders) files.DeleteFolder(folder);
    }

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
        var id = Guid.NewGuid();
        var folder = $"ad-requests/{id:N}";
        string imagePath;
        using (var scope = _factory.Services.CreateScope())
        {
            var files = scope.ServiceProvider.GetRequiredService<IFileStorage>();
            imagePath = withImage ? await files.SaveBytesAsync(Png, folder, "image.png") : $"{folder}/image.png";
        }
        _folders.Add(folder);

        var request = new AdRequest
        {
            Id = id,
            ReferenceNo = "ADR-T-" + Guid.NewGuid().ToString("N")[..12],
            CompanyName = company ?? "Fix It Co " + Guid.NewGuid().ToString("N")[..8],
            ContactName = "Omar",
            Email = $"ads-{Guid.NewGuid():N}@test.local",
            Phone = "0791234567",
            Description = "We fix leaks and damp walls.",
            ImagePath = imagePath,
            Status = status,
            CreatedAt = DateTime.UtcNow
        };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Tafaqqad.Api.Data.AppDbContext>();
            db.AdRequests.Add(request);
            await db.SaveChangesAsync();
        }
        return request;
    }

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
}