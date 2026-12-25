using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// PC1 + PC2: cancelling a paid booking gives the client's money back.
[Collection(ApiCollection.Name)]
public class PaidCancelTests
{
    private const decimal Price = 60m;
    private readonly TafaqqadFactory _factory;

    public PaidCancelTests(TafaqqadFactory factory) => _factory = factory;

    /// A booking with a payment, scheduled the given number of days from today (Jordan calendar).
    private async Task<(Booking Booking, User Client, Office Office)> AddPaidBookingAsync(
        int daysFromToday, BookingStatus status = BookingStatus.Paid, string? providerRef = "FAKE-CHARGE")
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, status);
        await _factory.QueryAsync(async db =>
        {
            var saved = await db.Bookings.SingleAsync(b => b.Id == booking.Id);
            saved.ScheduledDate = JordanClock.Today.AddDays(daysFromToday);
            saved.FinalPrice = Price;
            db.Payments.Add(new Payment
            {
                Id = Guid.NewGuid(),
                BookingId = booking.Id,
                Amount = Price,
                Status = PaymentStatus.Paid,
                PaidAt = DateTime.UtcNow,
                ProviderRef = providerRef
            });
            await db.SaveChangesAsync();
            return 0;
        });
        return (booking, client, office);
    }

    private Task<Booking> ReadAsync(Guid id) =>
        _factory.QueryAsync(db => db.Bookings.AsNoTracking().Include(b => b.Payment).SingleAsync(b => b.Id == id));

    private Task<HttpResponseMessage> ClientCancelAsync(User client, Guid id) =>
        _factory.CreateClientFor(client).PostAsJsonAsync(
            $"/api/client/bookings/{id}/cancel", new { reason = "Changed my mind" });

    private async Task<HttpResponseMessage> OfficeCancelAsync(Office office, Guid id, string code) =>
        await _factory.CreateClientFor(await _factory.OwnerOfAsync(office)).PostAsJsonAsync(
            $"/api/office/orders/{id}/cancel", new { code });

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private async Task AssertStillPaidAsync(Guid id, BookingStatus expected)
    {
        var saved = await ReadAsync(id);
        Assert.Equal(expected, saved.Status);
        Assert.Equal(PaymentStatus.Paid, saved.Payment!.Status);
        Assert.Null(saved.Payment.RefundAmount);
    }

    [Theory]
    [InlineData(5, 100)]
    [InlineData(2, 100)]
    [InlineData(1, 50)]      // the day before
    [InlineData(0, 50)]      // the day itself
    [InlineData(-1, 100)]    // the day passed and nobody came
    public async Task Client_cancel_refunds_by_the_policy(int daysFromToday, int percent)
    {
        var (booking, client, office) = await AddPaidBookingAsync(daysFromToday);

        var response = await ClientCancelAsync(client, booking.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var expected = Price * percent / 100m;
        var refund = (await JsonOf(response)).GetProperty("refund");
        Assert.Equal(percent, refund.GetProperty("percent").GetInt32());
        Assert.Equal(expected, refund.GetProperty("amount").GetDecimal());

        var saved = await ReadAsync(booking.Id);
        Assert.Equal(BookingStatus.Cancelled, saved.Status);
        Assert.Equal(UserRole.Client, saved.CancelledByRole);
        Assert.Equal(PaymentStatus.Refunded, saved.Payment!.Status);
        Assert.Equal(expected, saved.Payment.RefundAmount);
        Assert.NotNull(saved.Payment.RefundedAt);

        var owner = await _factory.OwnerOfAsync(office);
        Assert.NotEmpty(_factory.Emails.SentTo(owner.Email));
    }

    [Fact]
    public async Task Office_cancel_always_refunds_everything()
    {
        // The day before: the client would get 50%, but the office cancels, so it is 100%
        var (booking, client, office) = await AddPaidBookingAsync(daysFromToday: 1);

        var response = await OfficeCancelAsync(office, booking.Id, "EngineerUnavailable");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await ReadAsync(booking.Id);
        Assert.Equal(BookingStatus.Cancelled, saved.Status);
        Assert.Equal(UserRole.Office, saved.CancelledByRole);
        Assert.False(string.IsNullOrWhiteSpace(saved.CancellationReason));
        Assert.Equal(PaymentStatus.Refunded, saved.Payment!.Status);
        Assert.Equal(Price, saved.Payment.RefundAmount);
        Assert.NotEmpty(_factory.Emails.SentTo(client.Email));
    }

    [Fact]
    public async Task Office_cannot_cancel_a_request_it_has_not_accepted()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.Requested);

        var response = await OfficeCancelAsync(office, booking.Id, "Other");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("CANNOT_CANCEL", (await JsonOf(response)).GetProperty("code").GetString());
        Assert.Equal(BookingStatus.Requested, (await ReadAsync(booking.Id)).Status);
    }

    [Fact]
    public async Task Nobody_can_cancel_after_the_inspection_started()
    {
        var (booking, client, office) = await AddPaidBookingAsync(0, BookingStatus.InProgress);

        var byClient = await ClientCancelAsync(client, booking.Id);
        var byOffice = await OfficeCancelAsync(office, booking.Id, "Other");

        Assert.Equal(HttpStatusCode.Conflict, byClient.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, byOffice.StatusCode);
        await AssertStillPaidAsync(booking.Id, BookingStatus.InProgress);
    }

    [Fact]
    public async Task A_failed_refund_cancels_nothing()
    {
        // The fake gateway refuses a refund when the charge has no reference
        var (booking, client, _) = await AddPaidBookingAsync(5, providerRef: null);

        var response = await ClientCancelAsync(client, booking.Id);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("REFUND_FAILED", (await JsonOf(response)).GetProperty("code").GetString());
        await AssertStillPaidAsync(booking.Id, BookingStatus.Paid);
    }
}