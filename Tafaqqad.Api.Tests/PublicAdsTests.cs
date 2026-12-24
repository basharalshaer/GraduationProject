using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// AD4: the public side of the ads (what the report page asks for, the image, the clicks).
/// These tests only use the last three report sections, because the admin tests use the first two,
/// and they remove their own ads afterwards so the ads of one test never show up in another.
[Collection(ApiCollection.Name)]
public class PublicAdsTests : IDisposable
{
    private static int _ipCounter;

    private readonly TafaqqadFactory _factory;
    private readonly List<string> _folders = new();     // image folders to remove after the test
    private readonly List<Guid> _adIds = new();         // ads to remove after the test

    public PublicAdsTests(TafaqqadFactory factory) => _factory = factory;

    public void Dispose()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.MaintenanceAds.Where(a => _adIds.Contains(a.Id)).ExecuteDelete();   // the sections and clicks go with them
        }
        _factory.DeleteImages(_folders);
    }

    // Own IP per client: the click limit and the global limit are counted per IP
    private HttpClient NewClient()
    {
        var n = Interlocked.Increment(ref _ipCounter);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TafaqqadFactory.TestIpHeader, $"10.50.{n / 250}.{n % 250 + 1}");
        return client;
    }

    private async Task<HttpClient> AdminHttpAsync()
    {
        var client = _factory.CreateClientFor(await _factory.GetAdminAsync());
        var n = Interlocked.Increment(ref _ipCounter);
        client.DefaultRequestHeaders.Add(TafaqqadFactory.TestIpHeader, $"10.50.{n / 250}.{n % 250 + 1}");
        return client;
    }

    // The sections these tests use: the third, fourth and fifth
    private async Task<List<Guid>> SectionsAsync() => (await _factory.SectionIdsAsync()).Skip(2).Take(3).ToList();

    /// An ad put straight into the database, so any state (running, ended, stopped, not started) can be made.
    private async Task<MaintenanceAd> AddAdAsync(
        IEnumerable<Guid> sections, string? company = null,
        int startsInDays = -1, int endsInDays = 30, bool stopped = false)
    {
        var request = await _factory.AddAdRequestAsync(AdRequestStatus.Approved, company);
        _folders.Add(AdTestData.FolderOf(request));

        var ad = new MaintenanceAd
        {
            Id = Guid.NewGuid(),
            AdRequestId = request.Id,
            CompanyName = request.CompanyName,
            Description = request.Description,
            Phone = request.Phone,
            ImagePath = request.ImagePath,
            StartsAt = DateTime.UtcNow.AddDays(startsInDays),
            EndsAt = DateTime.UtcNow.AddDays(endsInDays),
            DeactivatedAt = stopped ? DateTime.UtcNow.AddHours(-1) : null,
            CreatedAt = DateTime.UtcNow,
            Sections = sections.Select(s => new MaintenanceAdSection { SectionTypeId = s }).ToList()
        };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.MaintenanceAds.Add(ad);
            await db.SaveChangesAsync();
        }
        _adIds.Add(ad.Id);
        return ad;
    }

    private static string AdsUrl(params Guid[] sections) =>
        "/api/ads?" + string.Join("&", sections.Select(s => $"sectionTypeIds={s}"));

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    [Fact]
    public async Task A_running_ad_is_given_to_anyone_who_asks_for_its_section()
    {
        var sections = await SectionsAsync();
        var ad = await AddAdAsync(new[] { sections[0] });

        var response = await NewClient().GetAsync(AdsUrl(sections[0]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var items = (await JsonOf(response)).EnumerateArray().ToList();
        var item = Assert.Single(items);
        Assert.Equal(ad.Id, item.GetProperty("adId").GetGuid());
        Assert.Equal(sections[0], item.GetProperty("sectionTypeId").GetGuid());
        Assert.Equal(ad.CompanyName, item.GetProperty("companyName").GetString());
        Assert.Equal(ad.Description, item.GetProperty("description").GetString());
        Assert.Equal("0791234567", item.GetProperty("phone").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("websiteUrl").ValueKind);
        Assert.Equal($"/api/ads/{ad.Id}/image", item.GetProperty("imageUrl").GetString());
    }

    [Fact]
    public async Task Only_a_running_ad_is_shown_not_an_ended_stopped_or_not_started_one()
    {
        var sections = await SectionsAsync();
        await AddAdAsync(new[] { sections[0] }, endsInDays: -1);                      // the last day passed
        await AddAdAsync(new[] { sections[1] }, stopped: true);                       // stopped by the admin
        await AddAdAsync(new[] { sections[2] }, startsInDays: 1, endsInDays: 10);     // has not started yet

        var response = await NewClient().GetAsync(AdsUrl(sections.ToArray()));

        Assert.Empty((await JsonOf(response)).EnumerateArray());
    }

    [Fact]
    public async Task The_same_ad_is_never_shown_under_two_sections()
    {
        var sections = await SectionsAsync();
        var both = await AddAdAsync(new[] { sections[0], sections[1] });      // wants both sections
        var second = await AddAdAsync(new[] { sections[1] });                 // wants only the second

        var response = await NewClient().GetAsync(AdsUrl(sections[0], sections[1]));

        var items = (await JsonOf(response)).EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal(both.Id, items[0].GetProperty("adId").GetGuid());        // the first section can only get this one
        Assert.Equal(second.Id, items[1].GetProperty("adId").GetGuid());      // so the second section gets the other
    }

    [Fact]
    public async Task A_section_gets_three_ads_at_most_and_all_the_companies_get_their_turn()
    {
        var sections = await SectionsAsync();
        var ads = new List<MaintenanceAd>();
        for (var i = 0; i < 4; i++) ads.Add(await AddAdAsync(new[] { sections[0] }));    // four companies, three places
        var client = NewClient();

        var seen = new HashSet<Guid>();
        var firsts = new HashSet<Guid>();
        for (var i = 0; i < 40; i++)
        {
            var items = (await JsonOf(await client.GetAsync(AdsUrl(sections[0])))).EnumerateArray().ToList();
            Assert.Equal(3, items.Count);
            var ids = items.Select(x => x.GetProperty("adId").GetGuid()).ToList();
            Assert.Equal(3, ids.Distinct().Count());
            Assert.All(items, x => Assert.Equal(sections[0], x.GetProperty("sectionTypeId").GetGuid()));
            foreach (var id in ids) seen.Add(id);
            firsts.Add(ids[0]);
        }

        Assert.Equal(ads.Select(a => a.Id).OrderBy(x => x), seen.OrderBy(x => x));   // nobody is left out
        Assert.True(firsts.Count > 1);                                                // and the first place changes too
    }

    [Fact]
    public async Task Only_three_sections_get_ads()
    {
        var sections = await SectionsAsync();
        var all = await _factory.SectionIdsAsync();
        foreach (var section in all) await AddAdAsync(new[] { section });     // an ad for every section

        // the page lists five sections: the answer stops after three sections, in the order the page asked
        var asked = sections.Concat(all.Take(2)).ToArray();
        var response = await NewClient().GetAsync(AdsUrl(asked));

        var items = (await JsonOf(response)).EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        Assert.Equal(sections, items.Select(i => i.GetProperty("sectionTypeId").GetGuid()).ToList());
    }

    [Fact]
    public async Task Asking_for_nothing_or_for_unknown_sections_gives_an_empty_list_and_a_bad_id_is_refused()
    {
        var client = NewClient();

        Assert.Empty((await JsonOf(await client.GetAsync("/api/ads"))).EnumerateArray());
        Assert.Empty((await JsonOf(await client.GetAsync(AdsUrl(Guid.NewGuid())))).EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/ads?sectionTypeIds=not-a-guid")).StatusCode);
    }

    [Fact]
    public async Task The_image_is_public_while_the_ad_runs_and_a_404_otherwise()
    {
        var sections = await SectionsAsync();
        var running = await AddAdAsync(new[] { sections[0] });
        var ended = await AddAdAsync(new[] { sections[0] }, endsInDays: -1);
        var stopped = await AddAdAsync(new[] { sections[0] }, stopped: true);
        var client = NewClient();

        var response = await client.GetAsync($"/api/ads/{running.Id}/image");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(AdTestData.Png, await response.Content.ReadAsByteArrayAsync());

        foreach (var id in new[] { ended.Id, stopped.Id, Guid.NewGuid() })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/ads/{id}/image")).StatusCode);
    }

    [Fact]
    public async Task A_click_on_a_running_ad_is_counted_without_any_visitor_data()
    {
        var sections = await SectionsAsync();
        var ad = await AddAdAsync(new[] { sections[0] });
        var client = NewClient();

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/ads/{ad.Id}/click", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/ads/{ad.Id}/click", null)).StatusCode);

        var clicks = await _factory.QueryAsync(db => db.AdClicks.AsNoTracking().Where(c => c.AdId == ad.Id).ToListAsync());
        Assert.Equal(2, clicks.Count);
        Assert.All(clicks, c => Assert.True(c.CreatedAt > DateTime.UtcNow.AddMinutes(-1)));

        // the admin sees the numbers next to the ad
        var admin = await AdminHttpAsync();
        var list = await JsonOf(await admin.GetAsync($"/api/admin/ads?search={Uri.EscapeDataString(ad.CompanyName)}"));
        var item = list.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(2, item.GetProperty("clicks").GetInt32());
        Assert.Equal(2, item.GetProperty("clicksLast30Days").GetInt32());
    }

    [Fact]
    public async Task A_click_on_an_ad_that_is_not_running_is_refused_and_not_counted()
    {
        var sections = await SectionsAsync();
        var ended = await AddAdAsync(new[] { sections[0] }, endsInDays: -1);
        var stopped = await AddAdAsync(new[] { sections[0] }, stopped: true);
        var client = NewClient();

        foreach (var id in new[] { ended.Id, stopped.Id, Guid.NewGuid() })
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/ads/{id}/click", null)).StatusCode);

        var count = await _factory.QueryAsync(db => db.AdClicks.CountAsync(c => c.AdId == ended.Id || c.AdId == stopped.Id));
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task One_ip_can_send_only_twenty_clicks_a_minute()
    {
        var sections = await SectionsAsync();
        var ad = await AddAdAsync(new[] { sections[0] });
        var client = NewClient();

        for (var i = 0; i < 20; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/ads/{ad.Id}/click", null)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsync($"/api/ads/{ad.Id}/click", null)).StatusCode);

        var count = await _factory.QueryAsync(db => db.AdClicks.CountAsync(c => c.AdId == ad.Id));
        Assert.Equal(20, count);
    }
}