using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

[Collection(ApiCollection.Name)]
public class FeaturedOfficesTests
{
    private readonly TafaqqadFactory _factory;

    public FeaturedOfficesTests(TafaqqadFactory factory) => _factory = factory;

    private static string FeatureUrl(Guid officeId) => $"/api/admin/offices/{officeId}/feature";

    private static string UnfeatureUrl(Guid officeId) => $"/api/admin/offices/{officeId}/unfeature";

    /// A Jordan calendar day as the API expects it ("yyyy-MM-dd").
    private static string DayFromToday(int days) => JordanClock.Today.AddDays(days).ToString("yyyy-MM-dd");

    private async Task<HttpClient> AdminHttpAsync() => _factory.CreateClientFor(await _factory.GetAdminAsync());

    private static async Task<string?> CodeOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString();
    }

    private Task<DateTime?> FeaturedUntilOfAsync(Guid officeId) =>
        _factory.QueryAsync(db => db.Offices.AsNoTracking()
            .Where(o => o.Id == officeId).Select(o => o.FeaturedUntil).SingleAsync());

    private Task SetFeaturedUntilAsync(Guid officeId, DateTime? until) =>
        _factory.QueryAsync(async db =>
        {
            var office = await db.Offices.SingleAsync(o => o.Id == officeId);
            office.FeaturedUntil = until;
            return await db.SaveChangesAsync();
        });

    /// The public list shows at most 8 offices, so tests that read it start from a clean slate.
    private Task ClearAllFeaturedAsync() =>
        _factory.QueryAsync(async db =>
        {
            var featured = await db.Offices.Where(o => o.FeaturedUntil != null).ToListAsync();
            foreach (var office in featured) office.FeaturedUntil = null;
            return await db.SaveChangesAsync();
        });

    private async Task<List<Guid>> PublicFeaturedIdsAsync(int count = 8)
    {
        var response = await _factory.CreateClient().GetAsync($"/api/offices/featured?count={count}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("id").GetGuid()).ToList();
    }

    [Fact]
    public async Task Featuring_an_office_lasts_through_the_whole_last_day_in_Jordan_time_and_writes_an_audit_row()
    {
        var office = await _factory.AddOfficeAsync();
        var admin = await AdminHttpAsync();
        var lastDay = JordanClock.Today.AddDays(10);

        var response = await admin.PostAsJsonAsync(FeatureUrl(office.Id), new { until = lastDay.ToString("yyyy-MM-dd") });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
            Assert.True(json.RootElement.GetProperty("isFeatured").GetBoolean());

        // the cut-off is the start of the day after the last featured day (Jordan time)
        var expected = JordanClock.StartOfDayUtc(lastDay.AddDays(1));
        Assert.Equal((DateTime?)expected, await FeaturedUntilOfAsync(office.Id));

        var audit = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "OfficeFeatured" && a.OfficeId == office.Id).ToListAsync());
        var row = Assert.Single(audit);
        Assert.Null(row.OldValue);
        Assert.Equal(expected.ToString("O"), row.NewValue);
    }

    [Fact]
    public async Task Featuring_again_changes_the_end_date_and_the_audit_row_keeps_the_old_one()
    {
        var office = await _factory.AddOfficeAsync();
        var admin = await AdminHttpAsync();

        Assert.Equal(HttpStatusCode.OK,
            (await admin.PostAsJsonAsync(FeatureUrl(office.Id), new { until = DayFromToday(5) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await admin.PostAsJsonAsync(FeatureUrl(office.Id), new { until = DayFromToday(20) })).StatusCode);

        var rows = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "OfficeFeatured" && a.OfficeId == office.Id)
            .OrderBy(a => a.CreatedAt).ToListAsync());
        Assert.Equal(2, rows.Count);
        Assert.Equal(rows[0].NewValue, rows[1].OldValue);
        Assert.NotEqual(rows[0].NewValue, rows[1].NewValue);
    }

    [Fact]
    public async Task Only_an_admin_can_feature_or_unfeature()
    {
        var office = await _factory.AddOfficeAsync();
        var owner = await _factory.OwnerOfAsync(office);
        var body = new { until = DayFromToday(5) };

        var asOwner = _factory.CreateClientFor(owner);
        Assert.Equal(HttpStatusCode.Forbidden, (await asOwner.PostAsJsonAsync(FeatureUrl(office.Id), body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await asOwner.PostAsync(UnfeatureUrl(office.Id), null)).StatusCode);

        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(FeatureUrl(office.Id), body)).StatusCode);

        Assert.Null(await FeaturedUntilOfAsync(office.Id));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(400)]
    public async Task A_past_date_or_a_date_more_than_a_year_away_gives_400_INVALID_UNTIL(int daysFromToday)
    {
        var office = await _factory.AddOfficeAsync();
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync(FeatureUrl(office.Id), new { until = DayFromToday(daysFromToday) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_UNTIL", await CodeOf(response));
        Assert.Null(await FeaturedUntilOfAsync(office.Id));
    }

    [Fact]
    public async Task A_request_without_a_date_gives_400()
    {
        var office = await _factory.AddOfficeAsync();
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync(FeatureUrl(office.Id), new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(await FeaturedUntilOfAsync(office.Id));
    }

    [Fact]
    public async Task An_unknown_office_gives_404()
    {
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync(FeatureUrl(Guid.NewGuid()), new { until = DayFromToday(5) });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(OfficeStatus.Incomplete)]
    [InlineData(OfficeStatus.Suspended)]
    public async Task An_office_that_is_not_active_cannot_be_featured(OfficeStatus status)
    {
        var office = await _factory.AddOfficeAsync(status);
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync(FeatureUrl(office.Id), new { until = DayFromToday(5) });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("OFFICE_NOT_ACTIVE", await CodeOf(response));
        Assert.Null(await FeaturedUntilOfAsync(office.Id));
    }

    [Fact]
    public async Task Unfeaturing_clears_the_date_and_writes_an_audit_row_and_a_second_try_gives_409_NOT_FEATURED()
    {
        var office = await _factory.AddOfficeAsync();
        var admin = await AdminHttpAsync();
        await SetFeaturedUntilAsync(office.Id, DateTime.UtcNow.AddDays(5));

        var first = await admin.PostAsync(UnfeatureUrl(office.Id), null);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Null(await FeaturedUntilOfAsync(office.Id));

        var audit = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "OfficeUnfeatured" && a.OfficeId == office.Id).ToListAsync());
        var row = Assert.Single(audit);
        Assert.NotNull(row.OldValue);
        Assert.Null(row.NewValue);

        var second = await admin.PostAsync(UnfeatureUrl(office.Id), null);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("NOT_FEATURED", await CodeOf(second));
        var auditAfter = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .CountAsync(a => a.Action == "OfficeUnfeatured" && a.OfficeId == office.Id));
        Assert.Equal(1, auditAfter);
    }

    [Theory]
    [InlineData(false)]   // never featured
    [InlineData(true)]    // the featured period already ended
    public async Task Unfeaturing_an_office_that_is_not_featured_gives_409_NOT_FEATURED(bool periodEnded)
    {
        var office = await _factory.AddOfficeAsync();
        var admin = await AdminHttpAsync();
        if (periodEnded) await SetFeaturedUntilAsync(office.Id, DateTime.UtcNow.AddDays(-1));

        var response = await admin.PostAsync(UnfeatureUrl(office.Id), null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("NOT_FEATURED", await CodeOf(response));
    }

    [Fact]
    public async Task The_public_featured_list_shows_only_active_offices_whose_featured_period_has_not_ended()
    {
        await ClearAllFeaturedAsync();
        var current = await _factory.AddOfficeAsync();
        var ended = await _factory.AddOfficeAsync();
        var suspended = await _factory.AddOfficeAsync(OfficeStatus.Suspended);
        await _factory.AddOfficeAsync();   // active but never featured
        await SetFeaturedUntilAsync(current.Id, DateTime.UtcNow.AddDays(3));
        await SetFeaturedUntilAsync(ended.Id, DateTime.UtcNow.AddMinutes(-1));
        await SetFeaturedUntilAsync(suspended.Id, DateTime.UtcNow.AddDays(3));

        var ids = await PublicFeaturedIdsAsync();

        var only = Assert.Single(ids);
        Assert.Equal(current.Id, only);
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(0, 1)]    // below the minimum: treated as 1
    [InlineData(99, 3)]   // above the maximum: capped at 8, here there are only 3 featured offices
    public async Task The_count_parameter_limits_the_public_featured_list(int count, int expected)
    {
        await ClearAllFeaturedAsync();
        for (var i = 0; i < 3; i++)
        {
            var office = await _factory.AddOfficeAsync();
            await SetFeaturedUntilAsync(office.Id, DateTime.UtcNow.AddDays(3));
        }

        var ids = await PublicFeaturedIdsAsync(count);

        Assert.Equal(expected, ids.Count);
    }

    private async Task<JsonDocument> AdminListAsync(string query)
    {
        var admin = await AdminHttpAsync();
        var response = await admin.GetAsync($"/api/admin/offices?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static List<Guid> ItemIds(JsonDocument json) =>
        json.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

    [Fact]
    public async Task The_admin_featured_filter_returns_offices_whose_featured_period_is_running_in_any_status()
    {
        await ClearAllFeaturedAsync();
        var active = await _factory.AddOfficeAsync();
        var suspended = await _factory.AddOfficeAsync(OfficeStatus.Suspended);
        var ended = await _factory.AddOfficeAsync();
        await _factory.AddOfficeAsync();   // never featured
        await SetFeaturedUntilAsync(active.Id, DateTime.UtcNow.AddDays(3));
        await SetFeaturedUntilAsync(suspended.Id, DateTime.UtcNow.AddDays(3));
        await SetFeaturedUntilAsync(ended.Id, DateTime.UtcNow.AddMinutes(-1));

        using var json = await AdminListAsync("featured=true&pageSize=100");

        Assert.Equal(2, json.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(new[] { active.Id, suspended.Id }.OrderBy(i => i), ItemIds(json).OrderBy(i => i));
        Assert.All(json.RootElement.GetProperty("items").EnumerateArray(),
            i => Assert.True(i.GetProperty("isFeatured").GetBoolean()));
    }

    [Fact]
    public async Task The_admin_featured_filter_combines_with_the_status_filter()
    {
        await ClearAllFeaturedAsync();
        var active = await _factory.AddOfficeAsync();
        var suspended = await _factory.AddOfficeAsync(OfficeStatus.Suspended);
        await SetFeaturedUntilAsync(active.Id, DateTime.UtcNow.AddDays(3));
        await SetFeaturedUntilAsync(suspended.Id, DateTime.UtcNow.AddDays(3));

        using var json = await AdminListAsync("featured=true&status=Suspended&pageSize=100");

        var only = Assert.Single(ItemIds(json));
        Assert.Equal(suspended.Id, only);
    }

    [Fact]
    public async Task The_admin_featuredCount_counts_running_featured_offices_and_ignores_the_filters()
    {
        await ClearAllFeaturedAsync();
        var first = await _factory.AddOfficeAsync();
        var second = await _factory.AddOfficeAsync(OfficeStatus.Suspended);
        var ended = await _factory.AddOfficeAsync();
        await SetFeaturedUntilAsync(first.Id, DateTime.UtcNow.AddDays(3));
        await SetFeaturedUntilAsync(second.Id, DateTime.UtcNow.AddDays(3));
        await SetFeaturedUntilAsync(ended.Id, DateTime.UtcNow.AddMinutes(-1));

        // a search that matches nothing: the list is empty but the count of the tab is not
        using var json = await AdminListAsync("search=no-office-has-this-name-xyz");

        Assert.Equal(0, json.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(2, json.RootElement.GetProperty("featuredCount").GetInt32());
    }

    [Fact]
    public async Task The_office_dashboard_shows_the_featured_end_date()
    {
        var office = await _factory.AddOfficeAsync();
        var owner = await _factory.OwnerOfAsync(office);
        var http = _factory.CreateClientFor(owner);

        await SetFeaturedUntilAsync(office.Id, DateTime.UtcNow.AddDays(7));
        var featured = await http.GetAsync("/api/office/dashboard");
        Assert.Equal(HttpStatusCode.OK, featured.StatusCode);
        using (var json = JsonDocument.Parse(await featured.Content.ReadAsStringAsync()))
        {
            Assert.True(json.RootElement.GetProperty("isFeatured").GetBoolean());
            Assert.NotEqual(JsonValueKind.Null, json.RootElement.GetProperty("featuredUntil").ValueKind);
        }

        await SetFeaturedUntilAsync(office.Id, null);
        var plain = await http.GetAsync("/api/office/dashboard");
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        using (var json = JsonDocument.Parse(await plain.Content.ReadAsStringAsync()))
        {
            Assert.False(json.RootElement.GetProperty("isFeatured").GetBoolean());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("featuredUntil").ValueKind);
        }
    }
}