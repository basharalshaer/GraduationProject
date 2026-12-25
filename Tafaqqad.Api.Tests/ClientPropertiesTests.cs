using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// P1: the client's properties, each with its bookings and issued reports.
[Collection(ApiCollection.Name)]
public class ClientPropertiesTests
{
    private const string Url = "/api/client/properties";

    private readonly TafaqqadFactory _factory;
    public ClientPropertiesTests(TafaqqadFactory factory) => _factory = factory;

    private async Task SaveAsync(params object[] rows)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(rows);
        await db.SaveChangesAsync();
    }

    /// Another booking for a property that already has one.
    private async Task<Booking> BookAgainAsync(Booking first, BookingStatus status, int minutesLater)
    {
        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            ClientId = first.ClientId,
            OfficeId = first.OfficeId,
            PropertyId = first.PropertyId,
            ScheduledDate = first.ScheduledDate,
            Status = status,
            InitialPrice = 50m,
            CreatedAt = first.CreatedAt.AddMinutes(minutesLater)
        };
        await SaveAsync(booking);
        return booking;
    }

    private async Task<string> AddReportAsync(Booking booking, ReportStatus status)
    {
        var user = await _factory.AddUserAsync(UserRole.Engineer, "Eng Properties");
        var engineer = new Engineer
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            OfficeId = booking.OfficeId,
            Specialty = "Civil",
            SyndicateNo = "SYN-" + Guid.NewGuid().ToString("N")[..8]
        };
        var report = new InspectionReport
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            EngineerId = engineer.Id,
            ReportNo = "TST-" + Guid.NewGuid().ToString("N")[..12],
            Status = status,
            OverallScore = 80,
            IssuedAt = status == ReportStatus.Issued ? DateTime.UtcNow : null
        };
        await SaveAsync(engineer, report);
        return report.ReportNo;
    }

    [Fact]
    public async Task A_property_booked_twice_shows_once_with_both_bookings_and_only_the_issued_report()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var first = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);
        var second = await BookAgainAsync(first, BookingStatus.InProgress, minutesLater: 5);
        var issuedNo = await AddReportAsync(first, ReportStatus.Issued);
        await AddReportAsync(second, ReportStatus.Draft);

        var body = await _factory.CreateClientFor(client).GetFromJsonAsync<JsonElement>(Url);

        Assert.Equal(1, body.GetProperty("total").GetInt32());
        var item = Assert.Single(body.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(first.PropertyId, item.GetProperty("id").GetGuid());
        Assert.Equal("Apartment", item.GetProperty("property").GetProperty("type").GetString());
        Assert.Equal("Test street 1, Amman", item.GetProperty("property").GetProperty("address").GetString());

        var bookings = item.GetProperty("bookings").EnumerateArray().ToList();
        Assert.Equal(new[] { second.Id, first.Id }, bookings.Select(b => b.GetProperty("id").GetGuid()).ToArray());
        Assert.Equal(JsonValueKind.Null, bookings[0].GetProperty("report").ValueKind);        // a draft is never shown
        Assert.Equal(issuedNo, bookings[1].GetProperty("report").GetProperty("reportNo").GetString());
        Assert.Equal(80, bookings[1].GetProperty("report").GetProperty("overallScore").GetInt32());
        Assert.Equal(office.Name, bookings[1].GetProperty("officeName").GetString());
    }

    [Fact]
    public async Task An_unpaid_booking_whose_day_passed_is_marked_expired()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        await _factory.AddBookingAsync(client, office, BookingStatus.Requested);   // the helper books it in the past

        var body = await _factory.CreateClientFor(client).GetFromJsonAsync<JsonElement>(Url);

        var booking = body.GetProperty("items")[0].GetProperty("bookings")[0];
        Assert.Equal("Requested", booking.GetProperty("status").GetString());
        Assert.True(booking.GetProperty("isExpired").GetBoolean());
    }

    [Fact]
    public async Task A_client_never_sees_the_properties_of_another_client()
    {
        var office = await _factory.AddOfficeAsync();
        await _factory.AddBookingAsync(await _factory.AddClientAsync("Other Client"), office, BookingStatus.Completed);
        var me = await _factory.AddClientAsync();

        var body = await _factory.CreateClientFor(me).GetFromJsonAsync<JsonElement>(Url);

        Assert.Equal(0, body.GetProperty("total").GetInt32());
        Assert.Equal(0, body.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task The_last_booked_property_comes_first_and_pages_do_not_overlap()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var a = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);
        var b = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);
        await BookAgainAsync(a, BookingStatus.Requested, minutesLater: 60);        // the older property was booked again
        var http = _factory.CreateClientFor(client);

        var page1 = await http.GetFromJsonAsync<JsonElement>($"{Url}?page=1&pageSize=1");
        var page2 = await http.GetFromJsonAsync<JsonElement>($"{Url}?page=2&pageSize=1");

        Assert.Equal(2, page1.GetProperty("total").GetInt32());
        Assert.Equal(a.PropertyId, page1.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(b.PropertyId, page2.GetProperty("items")[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Only_a_logged_in_client_may_ask()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync(Url)).StatusCode);

        var engineer = await _factory.AddUserAsync(UserRole.Engineer, "Eng Properties");
        Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClientFor(engineer).GetAsync(Url)).StatusCode);
    }
}