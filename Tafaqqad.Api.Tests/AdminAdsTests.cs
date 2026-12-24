using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;

namespace Tafaqqad.Api.Tests;

/// AD3: the admin manages the approved ads (list, change the end day, stop).
[Collection(ApiCollection.Name)]
public class AdminAdsTests : IDisposable
{
    private static int _ipCounter;

    private readonly TafaqqadFactory _factory;
    private readonly List<string> _folders = new();     // image folders to remove after the test

    public AdminAdsTests(TafaqqadFactory factory) => _factory = factory;

    // The test saves real images under Uploads/, so remove them again
    public void Dispose() => _factory.DeleteImages(_folders);

    // Own IP per client: the global rate limit is counted per IP, so these tests never use up the shared one
    private static void UseOwnIp(HttpClient client)
    {
        var n = Interlocked.Increment(ref _ipCounter);
        client.DefaultRequestHeaders.Add(TafaqqadFactory.TestIpHeader, $"10.40.{n / 250}.{n % 250 + 1}");
    }

    private async Task<HttpClient> AdminHttpAsync()
    {
        var client = _factory.CreateClientFor(await _factory.GetAdminAsync());
        UseOwnIp(client);
        return client;
    }

    /// A request approved through the real endpoint, so the ad is exactly what the admin would get.
    private async Task<(AdRequest Request, Guid AdId)> AddAdAsync(string? company = null, int days = 30)
    {
        var request = await _factory.AddAdRequestAsync(company: company);
        _folders.Add(AdTestData.FolderOf(request));
        var sections = (await _factory.SectionIdsAsync()).Take(2).ToList();

        var admin = await AdminHttpAsync();
        var response = await admin.PostAsJsonAsync($"/api/admin/ad-requests/{request.Id}/approve",
            new { sectionTypeIds = sections, until = AdTestData.LastDay(days) });
        response.EnsureSuccessStatusCode();

        var adId = await _factory.QueryAsync(db => db.MaintenanceAds.AsNoTracking()
            .Where(a => a.AdRequestId == request.Id).Select(a => a.Id).SingleAsync());
        return (request, adId);
    }

    // The last day passed yesterday
    private Task EndInThePastAsync(Guid adId) => _factory.QueryAsync(db => db.MaintenanceAds
        .Where(a => a.Id == adId)
        .ExecuteUpdateAsync(s => s.SetProperty(a => a.EndsAt, DateTime.UtcNow.AddDays(-1))));

    private static async Task<string?> CodeOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private Task<MaintenanceAd> LoadAdAsync(Guid adId) =>
        _factory.QueryAsync(db => db.MaintenanceAds.AsNoTracking().SingleAsync(a => a.Id == adId));

    [Fact]
    public async Task Only_an_admin_can_use_the_ad_endpoints()
    {
        var (_, adId) = await AddAdAsync();
        var anonymous = _factory.CreateClient();
        UseOwnIp(anonymous);
        var client = _factory.CreateClientFor(await _factory.AddClientAsync());
        UseOwnIp(client);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/ads")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/ads")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/ads/section-types")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync($"/api/admin/ads/{adId}/duration", new { until = AdTestData.LastDay(5) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/admin/ads/{adId}/deactivate", null)).StatusCode);
    }

    [Fact]
    public async Task The_section_types_come_in_display_order()
    {
        var admin = await AdminHttpAsync();

        using var json = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/ads/section-types"));
        var names = json.RootElement.EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();

        Assert.Equal(5, names.Count);
        Assert.Equal("الحالة الإنشائية", names[0]);
        Assert.Contains("الكهرباء", names);
    }

    [Fact]
    public async Task The_list_shows_the_state_of_each_ad_and_filters_by_it()
    {
        var token = "Tok" + Guid.NewGuid().ToString("N")[..10];
        var (running, _) = await AddAdAsync($"{token} Running");
        var (ended, endedId) = await AddAdAsync($"{token} Ended");
        var (stopped, stoppedId) = await AddAdAsync($"{token} Stopped");
        await EndInThePastAsync(endedId);
        var admin = await AdminHttpAsync();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/ads/{stoppedId}/deactivate", null)).StatusCode);

        using (var all = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/ads?search={token}")))
        {
            Assert.Equal(3, all.RootElement.GetProperty("total").GetInt32());
            var states = all.RootElement.GetProperty("items").EnumerateArray()
                .ToDictionary(x => x.GetProperty("companyName").GetString()!, x => x.GetProperty("state").GetString());
            Assert.Equal("Active", states[running.CompanyName]);
            Assert.Equal("Expired", states[ended.CompanyName]);
            Assert.Equal("Deactivated", states[stopped.CompanyName]);

            var counts = all.RootElement.GetProperty("counts");
            Assert.True(counts.GetProperty("Active").GetInt32() >= 1);
            Assert.True(counts.GetProperty("Expired").GetInt32() >= 1);
            Assert.True(counts.GetProperty("Deactivated").GetInt32() >= 1);
        }

        foreach (var (filter, expected) in new[] { ("active", running), ("Expired", ended), ("DEACTIVATED", stopped) })
        {
            using var one = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/ads?state={filter}&search={token}"));
            Assert.Equal(1, one.RootElement.GetProperty("total").GetInt32());
            var item = one.RootElement.GetProperty("items")[0];
            Assert.Equal(expected.CompanyName, item.GetProperty("companyName").GetString());
            Assert.Equal(expected.Id, item.GetProperty("adRequestId").GetGuid());
            Assert.Equal(expected.ReferenceNo, item.GetProperty("referenceNo").GetString());
            Assert.Equal(2, item.GetProperty("sections").GetArrayLength());
            Assert.False(string.IsNullOrEmpty(item.GetProperty("sections")[0].GetProperty("name").GetString()));
        }

        var bad = await admin.GetAsync("/api/admin/ads?state=Bogus");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("INVALID_STATE", await CodeOf(bad));
    }

    [Fact]
    public async Task Stopping_a_running_ad_saves_the_time_and_writes_an_audit_row()
    {
        var (request, adId) = await AddAdAsync();
        var adminUser = await _factory.GetAdminAsync();
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsync($"/api/admin/ads/{adId}/deactivate", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var ad = await LoadAdAsync(adId);
        Assert.NotNull(ad.DeactivatedAt);

        var audit = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "AdDeactivated" && a.NewValue == request.ReferenceNo).ToListAsync());
        Assert.Equal(adminUser.Id, Assert.Single(audit).ActorUserId);
    }

    [Fact]
    public async Task An_ad_that_is_stopped_ended_or_unknown_cannot_be_stopped()
    {
        var (_, stoppedId) = await AddAdAsync();
        var (_, endedId) = await AddAdAsync();
        await EndInThePastAsync(endedId);
        var admin = await AdminHttpAsync();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/ads/{stoppedId}/deactivate", null)).StatusCode);

        var again = await admin.PostAsync($"/api/admin/ads/{stoppedId}/deactivate", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("NOT_ACTIVE", await CodeOf(again));

        var expired = await admin.PostAsync($"/api/admin/ads/{endedId}/deactivate", null);
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        Assert.Equal("NOT_ACTIVE", await CodeOf(expired));
        Assert.Null((await LoadAdAsync(endedId)).DeactivatedAt);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/admin/ads/{Guid.NewGuid()}/deactivate", null)).StatusCode);
    }

    [Fact]
    public async Task Two_admins_stopping_the_same_ad_succeed_only_once()
    {
        var (request, adId) = await AddAdAsync();
        var first = await AdminHttpAsync();
        var second = await AdminHttpAsync();

        var results = await Task.WhenAll(
            first.PostAsync($"/api/admin/ads/{adId}/deactivate", null),
            second.PostAsync($"/api/admin/ads/{adId}/deactivate", null));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        var audit = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .CountAsync(a => a.Action == "AdDeactivated" && a.NewValue == request.ReferenceNo));
        Assert.Equal(1, audit);
    }

    [Fact]
    public async Task Changing_the_end_day_moves_the_cut_off_and_writes_an_audit_row()
    {
        var (request, adId) = await AddAdAsync(days: 10);
        var before = await LoadAdAsync(adId);
        var lastDay = JordanClock.Today.AddDays(60);
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync($"/api/admin/ads/{adId}/duration",
            new { until = lastDay.ToString("yyyy-MM-dd") });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await LoadAdAsync(adId);
        Assert.Equal(JordanClock.StartOfDayUtc(lastDay.AddDays(1)), after.EndsAt);
        Assert.Equal(before.StartsAt, after.StartsAt);

        var audit = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "AdDurationChanged" && a.NewValue!.StartsWith(request.ReferenceNo)).ToListAsync());
        var row = Assert.Single(audit);
        Assert.StartsWith(DateTime.SpecifyKind(before.EndsAt, DateTimeKind.Utc).ToString("O"), row.OldValue);
    }

    [Fact]
    public async Task Renewing_an_ended_or_stopped_ad_puts_it_back_on_air()
    {
        var (_, endedId) = await AddAdAsync();
        var (_, stoppedId) = await AddAdAsync();
        await EndInThePastAsync(endedId);
        var admin = await AdminHttpAsync();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/ads/{stoppedId}/deactivate", null)).StatusCode);
        var body = new { until = AdTestData.LastDay(20) };

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/admin/ads/{endedId}/duration", body)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/admin/ads/{stoppedId}/duration", body)).StatusCode);

        var ended = await LoadAdAsync(endedId);
        Assert.True(ended.EndsAt > DateTime.UtcNow);
        var stopped = await LoadAdAsync(stoppedId);
        Assert.Null(stopped.DeactivatedAt);
        Assert.True(stopped.EndsAt > DateTime.UtcNow);
    }

    [Fact]
    public async Task A_wrong_end_day_or_an_unknown_ad_is_refused()
    {
        var (_, adId) = await AddAdAsync(days: 10);
        var before = await LoadAdAsync(adId);
        var admin = await AdminHttpAsync();

        foreach (var days in new[] { -1, 367 })
        {
            var response = await admin.PostAsJsonAsync($"/api/admin/ads/{adId}/duration",
                new { until = AdTestData.LastDay(days) });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("INVALID_UNTIL", await CodeOf(response));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/admin/ads/{adId}/duration", new { })).StatusCode);
        Assert.Equal(before.EndsAt, (await LoadAdAsync(adId)).EndsAt);

        var missing = await admin.PostAsJsonAsync($"/api/admin/ads/{Guid.NewGuid()}/duration",
            new { until = AdTestData.LastDay(5) });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}