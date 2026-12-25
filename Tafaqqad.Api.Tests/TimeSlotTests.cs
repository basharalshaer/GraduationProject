using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// Task 5: the client chooses the morning or the afternoon when booking.
[Collection(ApiCollection.Name)]
public class TimeSlotTests
{
    private readonly TafaqqadFactory _factory;
    public TimeSlotTests(TafaqqadFactory factory) => _factory = factory;

    /// An office that prices apartments and is open every day from 9:00 until closeHour.
    private async Task<Office> BookableOfficeAsync(int closeHour = 17)
    {
        var office = await _factory.AddOfficeAsync();
        await _factory.QueryAsync(async db =>
        {
            foreach (var day in Enum.GetValues<DayOfWeek>())
                db.OfficeWorkingHours.Add(new OfficeWorkingHour
                {
                    Id = Guid.NewGuid(), OfficeId = office.Id, Weekday = day,
                    OpenTime = new TimeOnly(9, 0), CloseTime = new TimeOnly(closeHour, 0), IsClosed = false
                });
            db.OfficePrices.Add(new OfficePrice
            {
                Id = Guid.NewGuid(), OfficeId = office.Id, PropertyType = PropertyType.Apartment, PricePerM2 = 0.5m
            });
            await db.SaveChangesAsync();
            return 0;
        });
        return office;
    }

    private static Task<HttpResponseMessage> BookAsync(HttpClient http, Office office, string? timeSlot) =>
        http.PostAsJsonAsync("/api/client/bookings", new
        {
            officeId = office.Id,
            propertyType = "Apartment",
            scheduledDate = JordanClock.Today.AddDays(3).ToString("yyyy-MM-dd"),
            timeSlot,
            property = new { areaM2 = 100, address = "Slot street 5, Amman", lat = 31.95m, lng = 35.91m }
        });

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    [Theory]
    [InlineData("Morning")]
    [InlineData("Afternoon")]
    public async Task The_chosen_slot_is_shown_to_the_client_and_the_office(string slot)
    {
        var office = await BookableOfficeAsync();
        var client = _factory.CreateClientFor(await _factory.AddClientAsync());
        var officeClient = _factory.CreateClientFor(await _factory.OwnerOfAsync(office));

        var response = await BookAsync(client, office, slot);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(slot, created.GetProperty("timeSlot").GetString());

        var id = created.GetProperty("id").GetGuid();
        foreach (var (http, url) in new[] { (client, "/api/client/bookings"), (officeClient, "/api/office/orders") })
        {
            var details = await http.GetFromJsonAsync<JsonElement>($"{url}/{id}");
            Assert.Equal(slot, details.GetProperty("timeSlot").GetString());

            var list = await http.GetFromJsonAsync<JsonElement>(url);
            Assert.Equal(slot, list.GetProperty("items").EnumerateArray().Single().GetProperty("timeSlot").GetString());
        }
    }

    [Fact]
    public async Task The_slot_is_optional()
    {
        var office = await BookableOfficeAsync();
        var response = await BookAsync(_factory.CreateClientFor(await _factory.AddClientAsync()), office, null);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, created.GetProperty("timeSlot").ValueKind);
    }

    [Fact]
    public async Task An_unknown_slot_is_refused()
    {
        var office = await BookableOfficeAsync();
        var response = await BookAsync(_factory.CreateClientFor(await _factory.AddClientAsync()), office, "Midnight");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_TIME_SLOT", await CodeOf(response));
    }

    [Fact]
    public async Task An_office_that_closes_at_noon_takes_only_mornings()
    {
        var office = await BookableOfficeAsync(closeHour: 13);
        var client = _factory.CreateClientFor(await _factory.AddClientAsync());

        var afternoon = await BookAsync(client, office, "Afternoon");
        Assert.Equal(HttpStatusCode.BadRequest, afternoon.StatusCode);
        Assert.Equal("SLOT_CLOSED", await CodeOf(afternoon));

        Assert.Equal(HttpStatusCode.Created, (await BookAsync(client, office, "Morning")).StatusCode);
    }

    [Fact]
    public async Task The_engineer_sees_the_morning_before_the_afternoon()
    {
        var office = await _factory.AddOfficeAsync();
        var client = await _factory.AddClientAsync();
        var engineerUser = await _factory.AddUserAsync(UserRole.Engineer, "Slot Engineer");
        var afternoon = await _factory.AddBookingAsync(client, office, BookingStatus.Paid);   // booked first
        var morning = await _factory.AddBookingAsync(client, office, BookingStatus.Paid);
        await _factory.QueryAsync(async db =>
        {
            var engineer = new Engineer
            {
                Id = Guid.NewGuid(), UserId = engineerUser.Id, OfficeId = office.Id, Specialty = "Civil",
                YearsExperience = 5, SyndicateNo = "SYN-" + Guid.NewGuid().ToString("N")[..8]
            };
            db.Engineers.Add(engineer);
            foreach (var b in await db.Bookings.Where(b => b.OfficeId == office.Id).ToListAsync())
            {
                b.EngineerId = engineer.Id;
                b.ScheduledDate = JordanClock.Today.AddDays(2);
                b.TimeSlot = b.Id == morning.Id ? BookingTimeSlot.Morning : BookingTimeSlot.Afternoon;
            }
            await db.SaveChangesAsync();
            return 0;
        });

        var list = await _factory.CreateClientFor(engineerUser).GetFromJsonAsync<JsonElement>("/api/engineer/inspections");

        var ids = list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(new List<Guid> { morning.Id, afternoon.Id }, ids);
    }
}
