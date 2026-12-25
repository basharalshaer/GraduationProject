using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// P2: booking again for a property the client already has.
[Collection(ApiCollection.Name)]
public class BookSavedPropertyTests
{
    private const string BookingsUrl = "/api/client/bookings";

    private readonly TafaqqadFactory _factory;
    public BookSavedPropertyTests(TafaqqadFactory factory) => _factory = factory;

    private static string SoonDate => JordanClock.Today.AddDays(3).ToString("yyyy-MM-dd");

    /// An office that is open every day and prices apartments.
    private async Task<Office> BookableOfficeAsync(decimal pricePerM2)
    {
        var office = await _factory.AddOfficeAsync();
        await _factory.QueryAsync(async db =>
        {
            foreach (var day in Enum.GetValues<DayOfWeek>())
                db.OfficeWorkingHours.Add(new OfficeWorkingHour
                {
                    Id = Guid.NewGuid(),
                    OfficeId = office.Id,
                    Weekday = day,
                    OpenTime = new TimeOnly(9, 0),
                    CloseTime = new TimeOnly(17, 0),
                    IsClosed = false
                });
            db.OfficePrices.Add(new OfficePrice
            {
                Id = Guid.NewGuid(),
                OfficeId = office.Id,
                PropertyType = PropertyType.Apartment,
                PricePerM2 = pricePerM2
            });
            await db.SaveChangesAsync();
            return 0;
        });
        return office;
    }

    /// Books a new property the usual way and returns the saved row.
    private async Task<Property> BookNewPropertyAsync(HttpClient http, User client, Office office)
    {
        var response = await http.PostAsJsonAsync(BookingsUrl, new
        {
            officeId = office.Id,
            propertyType = "Apartment",
            scheduledDate = SoonDate,
            property = new { areaM2 = 120, address = "Saved street 7, Amman", lat = 31.95m, lng = 35.91m }
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await _factory.QueryAsync(db => db.Properties.AsNoTracking().SingleAsync(p => p.ClientId == client.Id));
    }

    private static Task<HttpResponseMessage> BookSavedAsync(HttpClient http, Office office, Guid propertyId) =>
        http.PostAsJsonAsync(BookingsUrl, new { officeId = office.Id, propertyId, scheduledDate = SoonDate });

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    [Fact]
    public async Task Booking_a_saved_property_reuses_its_row_and_takes_the_price_of_the_new_office()
    {
        var client = await _factory.AddClientAsync();
        var http = _factory.CreateClientFor(client);
        var saved = await BookNewPropertyAsync(http, client, await BookableOfficeAsync(0.5m));

        var response = await BookSavedAsync(http, await BookableOfficeAsync(0.75m), saved.Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(90m, created.GetProperty("initialPrice").GetDecimal());          // 120 m2 x 0.75
        Assert.Equal("Apartment", created.GetProperty("propertyType").GetString());

        // Still one property, now with two bookings
        var mine = await http.GetFromJsonAsync<JsonElement>("/api/client/properties");
        Assert.Equal(1, mine.GetProperty("total").GetInt32());
        Assert.Equal(2, mine.GetProperty("items")[0].GetProperty("bookings").GetArrayLength());
    }

    [Fact]
    public async Task The_property_of_another_client_and_an_unknown_one_are_both_not_found()
    {
        var office = await BookableOfficeAsync(0.5m);
        var other = await _factory.AddClientAsync("Other Client");
        var theirs = await BookNewPropertyAsync(_factory.CreateClientFor(other), other, office);
        var me = await _factory.AddClientAsync();
        var http = _factory.CreateClientFor(me);

        foreach (var id in new[] { theirs.Id, Guid.NewGuid() })
        {
            var response = await BookSavedAsync(http, office, id);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("PROPERTY_NOT_FOUND", await CodeOf(response));
        }
        Assert.False(await _factory.QueryAsync(db => db.Bookings.AnyAsync(b => b.ClientId == me.Id)));
    }

    [Fact]
    public async Task An_old_property_saved_without_a_location_is_refused()
    {
        var client = await _factory.AddClientAsync();
        var office = await BookableOfficeAsync(0.5m);
        var old = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);   // the helper saves no location

        var response = await BookSavedAsync(_factory.CreateClientFor(client), office, old.PropertyId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("LOCATION_REQUIRED", await CodeOf(response));
    }

    [Fact]
    public async Task Sending_both_a_saved_and_a_new_property_or_neither_is_refused()
    {
        var client = await _factory.AddClientAsync();
        var http = _factory.CreateClientFor(client);
        var office = await BookableOfficeAsync(0.5m);
        var saved = await BookNewPropertyAsync(http, client, office);

        var both = await http.PostAsJsonAsync(BookingsUrl, new
        {
            officeId = office.Id,
            propertyId = saved.Id,
            propertyType = "Apartment",
            scheduledDate = SoonDate,
            property = new { areaM2 = 50, address = "Another street 1, Amman", lat = 31.95m, lng = 35.91m }
        });
        var neither = await http.PostAsJsonAsync(BookingsUrl, new { officeId = office.Id, scheduledDate = SoonDate });

        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, neither.StatusCode);
    }
}