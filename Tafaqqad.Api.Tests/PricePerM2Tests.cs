using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// The office sets one price per square metre for each property type; the booking total is price x area.
[Collection(ApiCollection.Name)]
public class PricePerM2Tests
{
    private readonly TafaqqadFactory _factory;

    public PricePerM2Tests(TafaqqadFactory factory) => _factory = factory;

    private async Task<(Office Office, HttpClient OfficeClient)> OfficeWithHoursAsync()
    {
        var office = await _factory.AddOfficeAsync();
        var owner = await _factory.OwnerOfAsync(office);
        await _factory.QueryAsync(async db =>
        {
            foreach (var day in Enum.GetValues<DayOfWeek>())
                db.OfficeWorkingHours.Add(new OfficeWorkingHour
                {
                    Id = Guid.NewGuid(), OfficeId = office.Id, Weekday = day,
                    OpenTime = new TimeOnly(9, 0), CloseTime = new TimeOnly(17, 0), IsClosed = false
                });
            await db.SaveChangesAsync();
            return 0;
        });
        return (office, _factory.CreateClientFor(owner));
    }

    // The test office has no engineer, so saving prices makes it Incomplete: put it back to Active to be bookable
    private async Task SetPricesAsync(Office office, HttpClient officeClient, params object[] items)
    {
        var put = await officeClient.PutAsJsonAsync("/api/office/prices", new { items });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        await _factory.QueryAsync(async db =>
        {
            await db.Offices.Where(o => o.Id == office.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OfficeStatus.Active));
            return 0;
        });
    }

    private static object Item(string type, decimal price) => new { propertyType = type, pricePerM2 = price };

    private static async Task<string?> CodeOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static object BookingBody(Guid officeId, string type, decimal area) => new
    {
        officeId,
        propertyType = type,
        scheduledDate = JordanClock.Today.AddDays(3).ToString("yyyy-MM-dd"),
        property = new { areaM2 = area, address = "Test street 1, Amman", lat = 31.95m, lng = 35.91m }
    };

    [Fact]
    public async Task Office_saves_one_price_per_type_and_reads_it_back()
    {
        var (_, officeClient) = await OfficeWithHoursAsync();

        var put = await officeClient.PutAsJsonAsync("/api/office/prices",
            new { items = new[] { Item("Apartment", 0.5m), Item("Villa", 0.8m) } });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var list = await officeClient.GetFromJsonAsync<JsonElement>("/api/office/prices");
        Assert.Equal(2, list.GetArrayLength());
        Assert.Equal(0.5m, list[0].GetProperty("pricePerM2").GetDecimal());
        Assert.False(list[0].TryGetProperty("sizeBand", out _));
    }

    [Fact]
    public async Task Two_prices_for_the_same_type_are_refused()
    {
        var (_, officeClient) = await OfficeWithHoursAsync();

        var put = await officeClient.PutAsJsonAsync("/api/office/prices",
            new { items = new[] { Item("Apartment", 0.5m), Item("Apartment", 0.7m) } });

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.01)]
    [InlineData(1001)]
    public async Task A_price_outside_the_allowed_range_is_refused(double price)
    {
        var (_, officeClient) = await OfficeWithHoursAsync();

        var put = await officeClient.PutAsJsonAsync("/api/office/prices",
            new { items = new[] { Item("Apartment", (decimal)price) } });

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
    }

    [Fact]
    public async Task Booking_total_is_price_per_m2_times_area()
    {
        var (office, officeClient) = await OfficeWithHoursAsync();
        await SetPricesAsync(office, officeClient, Item("Apartment", 0.5m));
        var client = await _factory.AddClientAsync();

        var response = await _factory.CreateClientFor(client).PostAsJsonAsync("/api/client/bookings", BookingBody(office.Id, "Apartment", 85));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(42.5m, body.GetProperty("initialPrice").GetDecimal());
        Assert.Equal(0.5m, body.GetProperty("pricePerM2").GetDecimal());
        var saved = await _factory.QueryAsync(db => db.Bookings.AsNoTracking().SingleAsync(b => b.Id == body.GetProperty("id").GetGuid()));
        Assert.Equal(42.5m, saved.InitialPrice);
    }

    [Fact]
    public async Task Booking_total_is_rounded_to_two_decimals()
    {
        var (office, officeClient) = await OfficeWithHoursAsync();
        await SetPricesAsync(office, officeClient, Item("Land", 0.33m));
        var client = await _factory.AddClientAsync();

        var response = await _factory.CreateClientFor(client).PostAsJsonAsync("/api/client/bookings", BookingBody(office.Id, "Land", 100.5m));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(33.17m, body.GetProperty("initialPrice").GetDecimal());   // 0.33 x 100.5 = 33.165
    }

    [Fact]
    public async Task A_later_price_change_does_not_touch_an_existing_booking()
    {
        var (office, officeClient) = await OfficeWithHoursAsync();
        await SetPricesAsync(office, officeClient, Item("Villa", 1m));
        var client = await _factory.AddClientAsync();
        var created = await (await _factory.CreateClientFor(client).PostAsJsonAsync("/api/client/bookings", BookingBody(office.Id, "Villa", 200)))
            .Content.ReadFromJsonAsync<JsonElement>();

        await SetPricesAsync(office, officeClient, Item("Villa", 2m));

        var saved = await _factory.QueryAsync(db => db.Bookings.AsNoTracking().SingleAsync(b => b.Id == created.GetProperty("id").GetGuid()));
        Assert.Equal(200m, saved.InitialPrice);
    }

    [Fact]
    public async Task A_type_the_office_does_not_price_is_refused()
    {
        var (office, officeClient) = await OfficeWithHoursAsync();
        await SetPricesAsync(office, officeClient, Item("Apartment", 0.5m));
        var client = await _factory.AddClientAsync();

        var response = await _factory.CreateClientFor(client).PostAsJsonAsync("/api/client/bookings", BookingBody(office.Id, "Villa", 150));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("PRICE_NOT_FOUND", await CodeOf(response));
    }

    [Fact]
    public async Task Public_details_show_the_price_per_m2()
    {
        var (office, officeClient) = await OfficeWithHoursAsync();
        await SetPricesAsync(office, officeClient, Item("Apartment", 0.5m));

        var details = await _factory.CreateClient().GetFromJsonAsync<JsonElement>($"/api/offices/{office.Id}");

        Assert.Equal(0.5m, details.GetProperty("prices")[0].GetProperty("pricePerM2").GetDecimal());
        Assert.Equal(0.5m, details.GetProperty("startingPricePerM2").GetDecimal());
    }
}
