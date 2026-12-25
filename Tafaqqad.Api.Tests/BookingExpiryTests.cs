using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// Task 2: unpaid bookings that nobody answers are closed after 48 hours, or when their day starts.
[Collection(ApiCollection.Name)]
public class BookingExpiryTests
{
    private readonly TafaqqadFactory _factory;

    public BookingExpiryTests(TafaqqadFactory factory) => _factory = factory;

    /// A booking created long ago whose last status change was `hoursAgo` hours ago.
    private async Task<(Booking Booking, User Client, Office Office)> AddBookingAsync(
        BookingStatus status, int hoursAgo, int daysFromToday = 10)
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, status);
        await _factory.QueryAsync(async db =>
        {
            var saved = await db.Bookings.SingleAsync(b => b.Id == booking.Id);
            saved.ScheduledDate = JordanClock.Today.AddDays(daysFromToday);
            saved.CreatedAt = DateTime.UtcNow.AddHours(-hoursAgo - 100);
            db.BookingStatusHistories.Add(new BookingStatusHistory
            {
                Id = Guid.NewGuid(), BookingId = booking.Id, ToStatus = status,
                ChangedByUserId = client.Id, ChangedAt = DateTime.UtcNow.AddHours(-hoursAgo)
            });
            await db.SaveChangesAsync();
            return 0;
        });
        return (booking, client, office);
    }

    private async Task RunExpiryAsync()
    {
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BookingExpiryService>().RunAsync();
    }

    private Task<Booking> ReadAsync(Guid id) =>
        _factory.QueryAsync(db => db.Bookings.AsNoTracking().SingleAsync(b => b.Id == id));

    private Task<JsonElement> DetailsAsync(User client, Guid id) =>
        _factory.CreateClientFor(client).GetFromJsonAsync<JsonElement>($"/api/client/bookings/{id}");

    [Fact]
    public async Task Office_silent_for_48_hours_the_request_is_rejected_and_the_client_can_rebook()
    {
        var (booking, client, office) = await AddBookingAsync(BookingStatus.Requested, hoursAgo: 49);

        await RunExpiryAsync();

        var saved = await ReadAsync(booking.Id);
        Assert.Equal(BookingStatus.Rejected, saved.Status);
        Assert.Equal(RejectionReasonCode.NoResponse, saved.RejectionCode);

        var details = await DetailsAsync(client, booking.Id);
        Assert.Equal("NoResponse", details.GetProperty("rejectionCode").GetString());
        Assert.True(details.GetProperty("canRebook").GetBoolean());
        Assert.Equal("System", details.GetProperty("history").EnumerateArray().Last().GetProperty("changedBy").GetString());

        Assert.NotEmpty(_factory.Emails.SentTo(client.Email));
        Assert.NotEmpty(_factory.Emails.SentTo((await _factory.OwnerOfAsync(office)).Email));
    }

    [Theory]
    [InlineData(BookingStatus.PriceProposed)]
    [InlineData(BookingStatus.PriceApproved)]
    public async Task Client_silent_for_48_hours_the_booking_is_cancelled(BookingStatus status)
    {
        var (booking, client, office) = await AddBookingAsync(status, hoursAgo: 49);

        await RunExpiryAsync();

        var saved = await ReadAsync(booking.Id);
        Assert.Equal(BookingStatus.Cancelled, saved.Status);
        Assert.Null(saved.CancelledByRole);
        Assert.Equal(BookingExpiryService.ClientTimeoutReason, saved.CancellationReason);

        var forClient = await DetailsAsync(client, booking.Id);
        Assert.Equal("System", forClient.GetProperty("cancelledBy").GetString());

        var officeClient = _factory.CreateClientFor(await _factory.OwnerOfAsync(office));
        var forOffice = await officeClient.GetFromJsonAsync<JsonElement>($"/api/office/orders/{booking.Id}");
        Assert.Equal("System", forOffice.GetProperty("cancelledBy").GetString());
    }

    [Theory]
    [InlineData(BookingStatus.Requested)]
    [InlineData(BookingStatus.PriceProposed)]
    public async Task The_48_hours_count_from_the_last_change(BookingStatus status)
    {
        // Created more than 100 hours ago, but its last change was 47 hours ago
        var (booking, _, _) = await AddBookingAsync(status, hoursAgo: 47);

        await RunExpiryAsync();

        Assert.Equal(status, (await ReadAsync(booking.Id)).Status);
    }

    [Fact]
    public async Task An_unanswered_request_is_closed_when_its_day_starts()
    {
        var (today, _, _) = await AddBookingAsync(BookingStatus.Requested, hoursAgo: 1, daysFromToday: 0);
        var (tomorrow, _, _) = await AddBookingAsync(BookingStatus.Requested, hoursAgo: 1, daysFromToday: 1);

        await RunExpiryAsync();

        Assert.Equal(BookingStatus.Rejected, (await ReadAsync(today.Id)).Status);
        Assert.Equal(BookingStatus.Requested, (await ReadAsync(tomorrow.Id)).Status);
    }

    [Theory]
    [InlineData(BookingStatus.Paid)]
    [InlineData(BookingStatus.InProgress)]
    [InlineData(BookingStatus.Completed)]
    public async Task A_paid_booking_is_never_closed(BookingStatus status)
    {
        var (booking, _, _) = await AddBookingAsync(status, hoursAgo: 500, daysFromToday: 0);

        await RunExpiryAsync();

        Assert.Equal(status, (await ReadAsync(booking.Id)).Status);
    }

    [Fact]
    public async Task An_office_cannot_pick_the_system_reason()
    {
        var (booking, _, office) = await AddBookingAsync(BookingStatus.Requested, hoursAgo: 1);
        var officeClient = _factory.CreateClientFor(await _factory.OwnerOfAsync(office));

        var reasons = await officeClient.GetFromJsonAsync<JsonElement>("/api/office/orders/rejection-reasons");
        Assert.DoesNotContain(reasons.EnumerateArray(), r => r.GetProperty("code").GetString() == "NoResponse");

        var response = await officeClient.PostAsJsonAsync($"/api/office/orders/{booking.Id}/reject", new { code = "NoResponse" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(BookingStatus.Requested, (await ReadAsync(booking.Id)).Status);
    }
}
