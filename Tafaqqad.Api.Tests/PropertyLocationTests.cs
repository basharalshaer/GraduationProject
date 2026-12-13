using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// The pin (lat / lng) and the map link of a booking: at least one of them is required.
[Collection(ApiCollection.Name)]
public class PropertyLocationTests
{
    private readonly TafaqqadFactory _factory;

    public PropertyLocationTests(TafaqqadFactory factory) => _factory = factory;

    private async Task<Office> BookableOfficeAsync()
    {
        var office = await _factory.AddOfficeAsync();
        await _factory.QueryAsync(async db =>
        {
            foreach (var day in Enum.GetValues<DayOfWeek>())
                db.OfficeWorkingHours.Add(new OfficeWorkingHour
                {
                    Id = Guid.NewGuid(), OfficeId = office.Id, Weekday = day,
                    OpenTime = new TimeOnly(9, 0), CloseTime = new TimeOnly(17, 0), IsClosed = false
                });
            db.OfficePrices.Add(new OfficePrice { Id = Guid.NewGuid(), OfficeId = office.Id, PropertyType = PropertyType.Apartment, PricePerM2 = 0.5m });
            await db.SaveChangesAsync();
            return 0;
        });
        return office;
    }

    private async Task<(HttpResponseMessage Response, User Client)> BookAsync(Office office, object property)
    {
        var client = await _factory.AddClientAsync();
        var response = await _factory.CreateClientFor(client).PostAsJsonAsync("/api/client/bookings", new
        {
            officeId = office.Id,
            propertyType = "Apartment",
            scheduledDate = JordanClock.Today.AddDays(3).ToString("yyyy-MM-dd"),
            property
        });
        return (response, client);
    }

    private static object Property(decimal? lat = null, decimal? lng = null, string? locationUrl = null) =>
        new { areaM2 = 100, address = "Test street 1, Amman", lat, lng, locationUrl };

    private static async Task<string?> CodeOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    [Fact]
    public async Task Pin_and_link_are_saved_and_shown_to_the_client_and_the_office()
    {
        var office = await BookableOfficeAsync();
        const string link = "https://www.google.com/maps/place/Amman/@31.95,35.91,12z";

        var (response, client) = await BookAsync(office, Property(31.953812m, 35.910635m, link));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var saved = await _factory.QueryAsync(db => db.Properties.AsNoTracking().SingleAsync(p => p.ClientId == client.Id));
        Assert.Equal(31.953812m, saved.Lat);
        Assert.Equal(35.910635m, saved.Lng);
        Assert.Equal(link, saved.LocationUrl);

        var mine = await _factory.CreateClientFor(client).GetFromJsonAsync<JsonElement>($"/api/client/bookings/{id}");
        var property = mine.GetProperty("property");
        Assert.Equal(31.953812m, property.GetProperty("lat").GetDecimal());
        Assert.Equal(link, property.GetProperty("locationUrl").GetString());

        var owner = await _factory.OwnerOfAsync(office);
        var theirs = await _factory.CreateClientFor(owner).GetFromJsonAsync<JsonElement>($"/api/office/orders/{id}");
        Assert.Equal(link, theirs.GetProperty("property").GetProperty("locationUrl").GetString());
        Assert.Equal(35.910635m, theirs.GetProperty("property").GetProperty("lng").GetDecimal());
    }

    [Fact]
    public async Task A_booking_with_only_a_pin_works()
    {
        var office = await BookableOfficeAsync();

        var (response, client) = await BookAsync(office, Property(31.95m, 35.91m));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var saved = await _factory.QueryAsync(db => db.Properties.AsNoTracking().SingleAsync(p => p.ClientId == client.Id));
        Assert.Equal(31.95m, saved.Lat);
        Assert.Null(saved.LocationUrl);
    }

    [Fact]
    public async Task A_booking_with_only_a_link_works()
    {
        var office = await BookableOfficeAsync();

        var (response, client) = await BookAsync(office, Property(locationUrl: "https://maps.app.goo.gl/AbCdEf123"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var saved = await _factory.QueryAsync(db => db.Properties.AsNoTracking().SingleAsync(p => p.ClientId == client.Id));
        Assert.Null(saved.Lat);
        Assert.Equal("https://maps.app.goo.gl/AbCdEf123", saved.LocationUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_booking_without_pin_and_link_is_refused(string? link)
    {
        var office = await BookableOfficeAsync();

        var (response, _) = await BookAsync(office, Property(locationUrl: link));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("LOCATION_REQUIRED", await CodeOf(response));
    }

    [Fact]
    public async Task A_pin_with_only_one_coordinate_is_refused()
    {
        var office = await BookableOfficeAsync();

        // a valid link does not excuse a half pin
        var (response, _) = await BookAsync(office, Property(lat: 31.95m, locationUrl: "https://maps.app.goo.gl/AbCdEf123"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("LOCATION_INCOMPLETE", await CodeOf(response));
    }

    [Theory]
    [InlineData("https://www.google.com/maps/place/Amman")]
    [InlineData("https://maps.google.com/?q=31.95,35.91")]
    [InlineData("https://maps.app.goo.gl/AbCdEf123")]
    [InlineData("https://goo.gl/maps/AbCdEf123")]
    [InlineData("https://waze.com/ul?ll=31.95,35.91")]
    [InlineData("https://maps.apple.com/?ll=31.95,35.91")]
    [InlineData("https://www.openstreetmap.org/#map=17/31.95/35.91")]
    public async Task Links_of_known_map_sites_are_accepted(string link)
    {
        var office = await BookableOfficeAsync();

        var (response, _) = await BookAsync(office, Property(locationUrl: link));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://evil.example.com/maps")]
    [InlineData("https://www.google.com/search?q=maps")]
    [InlineData("https://maps.google.com.evil.example.com/x")]
    [InlineData("https://user:pass@maps.google.com/x")]
    [InlineData("ftp://maps.google.com/x")]
    [InlineData("not a link")]
    public async Task Other_links_are_refused(string link)
    {
        var office = await BookableOfficeAsync();

        var (response, _) = await BookAsync(office, Property(locationUrl: link));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_LOCATION_URL", await CodeOf(response));
    }

    [Fact]
    public async Task A_link_longer_than_500_characters_is_refused()
    {
        var office = await BookableOfficeAsync();

        var (response, _) = await BookAsync(office, Property(locationUrl: "https://www.google.com/maps/" + new string('a', 500)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
