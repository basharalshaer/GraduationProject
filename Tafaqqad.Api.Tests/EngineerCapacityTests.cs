using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// Task 4: an engineer can take up to MaxDailyInspections bookings on the same day.
[Collection(ApiCollection.Name)]
public class EngineerCapacityTests
{
    private readonly TafaqqadFactory _factory;

    public EngineerCapacityTests(TafaqqadFactory factory) => _factory = factory;

    private async Task<Guid> AddEngineerAsync(Office office, int maxDaily)
    {
        var user = await _factory.AddUserAsync(UserRole.Engineer, "Capacity Engineer");
        var id = Guid.NewGuid();
        await _factory.QueryAsync(async db =>
        {
            db.Engineers.Add(new Engineer
            {
                Id = id,
                UserId = user.Id,
                OfficeId = office.Id,
                Specialty = "Civil",
                YearsExperience = 5,
                SyndicateNo = "SYN-" + Guid.NewGuid().ToString("N")[..8],
                MaxDailyInspections = maxDaily
            });
            await db.SaveChangesAsync();
            return 0;
        });
        return id;
    }

    private async Task<List<Guid>> AddRequestedBookingsAsync(Office office, int count, DateOnly day)
    {
        var client = await _factory.AddClientAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
            ids.Add((await _factory.AddBookingAsync(client, office, BookingStatus.Requested)).Id);
        await _factory.QueryAsync(async db =>
        {
            await db.Bookings.Where(b => ids.Contains(b.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.ScheduledDate, day));
            return 0;
        });
        return ids;
    }

    [Fact]
    public async Task Engineer_takes_bookings_until_his_daily_limit()
    {
        var office = await _factory.AddOfficeAsync();
        var officeClient = _factory.CreateClientFor(await _factory.OwnerOfAsync(office));
        var engineerId = await AddEngineerAsync(office, maxDaily: 2);
        var ids = await AddRequestedBookingsAsync(office, 3, JordanClock.Today.AddDays(5));

        foreach (var id in ids.Take(2))
        {
            var ok = await officeClient.PostAsJsonAsync($"/api/office/orders/{id}/accept", new { engineerId, finalPrice = 50 });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        // The third booking sees him as full
        var list = await officeClient.GetAsync($"/api/office/orders/{ids[2]}/available-engineers");
        using (var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync()))
        {
            var me = json.RootElement.GetProperty("items").EnumerateArray()
                .Single(e => e.GetProperty("id").GetGuid() == engineerId);
            Assert.Equal(2, me.GetProperty("assignedThatDay").GetInt32());
            Assert.Equal(0, me.GetProperty("remaining").GetInt32());
            Assert.False(me.GetProperty("isAvailable").GetBoolean());
        }

        var full = await officeClient.PostAsJsonAsync($"/api/office/orders/{ids[2]}/accept", new { engineerId, finalPrice = 50 });
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        using (var json = JsonDocument.Parse(await full.Content.ReadAsStringAsync()))
            Assert.Equal("ENGINEER_BUSY", json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Office_changes_the_limit_within_1_to_8()
    {
        var office = await _factory.AddOfficeAsync();
        var officeClient = _factory.CreateClientFor(await _factory.OwnerOfAsync(office));
        var engineerId = await AddEngineerAsync(office, maxDaily: 3);
        object Body(int? max) => new
        {
            fullName = "Capacity Engineer",
            phone = "0790000000",
            specialty = "Civil",
            yearsExperience = 5,
            syndicateNo = "SYN-" + engineerId.ToString("N")[..8],
            maxDailyInspections = max
        };

        var tooMany = await officeClient.PutAsJsonAsync($"/api/office/engineers/{engineerId}", Body(9));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);

        var ok = await officeClient.PutAsJsonAsync($"/api/office/engineers/{engineerId}", Body(5));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        // Not sending the limit keeps it
        var keep = await officeClient.PutAsJsonAsync($"/api/office/engineers/{engineerId}", Body(null));
        Assert.Equal(HttpStatusCode.OK, keep.StatusCode);

        var saved = await _factory.QueryAsync(db => db.Engineers.AsNoTracking().SingleAsync(e => e.Id == engineerId));
        Assert.Equal(5, saved.MaxDailyInspections);
    }
}