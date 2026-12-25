using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// CM1: the platform's commission on paid bookings (10% in the tests, see TafaqqadFactory).
[Collection(ApiCollection.Name)]
public class CommissionTests
{
    private readonly TafaqqadFactory _factory;

    public CommissionTests(TafaqqadFactory factory) => _factory = factory;

    /// A booking of this office with a payment of 60 JOD and its commission.
    private async Task<(Booking Booking, User Client)> AddPaymentAsync(Office office, PaymentStatus status,
        DateTime? releasedAt = null, int daysFromToday = 5, decimal percent = 10m)
    {
        var client = await _factory.AddClientAsync();
        var booking = await _factory.AddBookingAsync(client, office,
            status == PaymentStatus.Released ? BookingStatus.Completed : BookingStatus.Paid);
        await _factory.QueryAsync(async db =>
        {
            var saved = await db.Bookings.SingleAsync(b => b.Id == booking.Id);
            saved.ScheduledDate = JordanClock.Today.AddDays(daysFromToday);
            saved.FinalPrice = 60m;
            var payment = new Payment
            {
                Id = Guid.NewGuid(),
                BookingId = booking.Id,
                Amount = 60m,
                Status = status,
                PaidAt = DateTime.UtcNow,
                ReleasedAt = releasedAt,
                ProviderRef = "FAKE-CHARGE",
                CommissionPercent = percent
            };
            CommissionPolicy.Apply(payment);
            db.Payments.Add(payment);
            await db.SaveChangesAsync();
            return 0;
        });
        return (booking, client);
    }

    private Task<Payment> PaymentOfAsync(Guid bookingId) =>
        _factory.QueryAsync(db => db.Payments.AsNoTracking().SingleAsync(p => p.BookingId == bookingId));

    private async Task<JsonElement> CommissionAsync(string query = "")
    {
        var admin = _factory.CreateClientFor(await _factory.GetAdminAsync());
        return await admin.GetFromJsonAsync<JsonElement>("/api/admin/commission" + query);
    }

    private static JsonElement? RowOf(JsonElement body, Office office)
    {
        foreach (var row in body.GetProperty("offices").EnumerateArray())
            if (row.GetProperty("officeId").GetGuid() == office.Id) return row;
        return null;
    }

    private static decimal Money(JsonElement parent, string name) => parent.GetProperty(name).GetDecimal();

    [Theory]
    [InlineData("60", "10", "6")]
    [InlineData("33.35", "10", "3.34")]     // 3.335 is rounded up
    [InlineData("60", "7.5", "4.5")]
    [InlineData("60", "0", "0")]
    [InlineData("0", "10", "0")]
    public void The_commission_is_a_percentage_with_two_decimals(string kept, string percent, string expected)
    {
        static decimal D(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(D(expected), CommissionPolicy.Amount(D(kept), D(percent)));
    }

    [Fact]
    public async Task Paying_saves_the_commission_and_only_the_office_sees_it()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.PriceApproved);
        await _factory.QueryAsync(async db =>
        {
            var saved = await db.Bookings.SingleAsync(b => b.Id == booking.Id);
            saved.ScheduledDate = JordanClock.Today.AddDays(5);
            saved.FinalPrice = 75m;
            return await db.SaveChangesAsync();
        });
        var http = _factory.CreateClientFor(client);

        var response = await http.PostAsJsonAsync($"/api/client/bookings/{booking.Id}/pay", new { method = "card" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payment = await PaymentOfAsync(booking.Id);
        Assert.Equal(75m, payment.Amount);              // the client pays the same price
        Assert.Equal(10m, payment.CommissionPercent);
        Assert.Equal(7.5m, payment.CommissionAmount);

        var owner = _factory.CreateClientFor(await _factory.OwnerOfAsync(office));
        var order = await owner.GetFromJsonAsync<JsonElement>($"/api/office/orders/{booking.Id}");
        Assert.Equal(7.5m, Money(order.GetProperty("payment"), "commissionAmount"));
        Assert.Equal(67.5m, Money(order.GetProperty("payment"), "netAmount"));

        var mine = await http.GetFromJsonAsync<JsonElement>($"/api/client/bookings/{booking.Id}");
        Assert.False(mine.GetProperty("payment").TryGetProperty("commissionAmount", out _));
    }

    [Theory]
    [InlineData(5, "0")]      // refunded 100%: nothing is left to share
    [InlineData(1, "3")]      // refunded 50%: 10% of the 30 JOD that stayed
    public async Task A_refund_lowers_the_commission(int daysFromToday, string expected)
    {
        var office = await _factory.AddOfficeAsync();
        var (booking, client) = await AddPaymentAsync(office, PaymentStatus.Paid, daysFromToday: daysFromToday);

        var response = await _factory.CreateClientFor(client).PostAsJsonAsync(
            $"/api/client/bookings/{booking.Id}/cancel", new { });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var commission = decimal.Parse(expected);
        Assert.Equal(commission, (await PaymentOfAsync(booking.Id)).CommissionAmount);

        var row = RowOf(await CommissionAsync(), office);
        if (commission == 0) Assert.Null(row);
        else
        {
            Assert.Equal(30m, Money(row!.Value, "collected"));
            Assert.Equal(3m, Money(row.Value, "commission"));
            Assert.Equal(27m, Money(row.Value, "officeNet"));
        }
    }

    [Fact]
    public async Task The_admin_sees_earned_and_pending_apart()
    {
        var before = await CommissionAsync();
        var office = await _factory.AddOfficeAsync();
        await AddPaymentAsync(office, PaymentStatus.Released, DateTime.UtcNow);
        await AddPaymentAsync(office, PaymentStatus.Released, DateTime.UtcNow);
        await AddPaymentAsync(office, PaymentStatus.Paid);
        await AddPaymentAsync(office, PaymentStatus.Released, DateTime.UtcNow, percent: 0m);   // paid before CM1

        var after = await CommissionAsync();

        Assert.Equal(10m, Money(after, "currentPercent"));
        decimal Added(string part) => Money(after.GetProperty(part), "commission") - Money(before.GetProperty(part), "commission");
        Assert.Equal(12m, Added("earned"));
        Assert.Equal(6m, Added("pending"));

        var row = RowOf(after, office)!.Value;
        Assert.Equal(2, row.GetProperty("bookings").GetInt32());
        Assert.Equal(120m, Money(row, "collected"));
        Assert.Equal(12m, Money(row, "commission"));
        Assert.Equal(108m, Money(row, "officeNet"));
    }

    [Fact]
    public async Task The_period_uses_jordan_days_and_includes_both_ends()
    {
        var office = await _factory.AddOfficeAsync();
        var start = JordanClock.StartOfDayUtc(new DateOnly(2026, 3, 10));
        var end = JordanClock.StartOfDayUtc(new DateOnly(2026, 3, 11));
        await AddPaymentAsync(office, PaymentStatus.Released, start.AddMinutes(-1));   // 9 March
        await AddPaymentAsync(office, PaymentStatus.Released, start);                  // 10 March, first moment
        await AddPaymentAsync(office, PaymentStatus.Released, end.AddMinutes(-1));     // 10 March, last minute
        await AddPaymentAsync(office, PaymentStatus.Released, end);                    // 11 March

        var row = RowOf(await CommissionAsync("?from=2026-03-10&to=2026-03-10"), office)!.Value;

        Assert.Equal(2, row.GetProperty("bookings").GetInt32());
    }

    [Fact]
    public async Task A_wrong_period_is_refused()
    {
        var admin = _factory.CreateClientFor(await _factory.GetAdminAsync());

        var response = await admin.GetAsync("/api/admin/commission?from=2026-03-11&to=2026-03-10");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("INVALID_PERIOD", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Only_the_admin_can_open_it()
    {
        var office = await _factory.AddOfficeAsync();
        var owner = _factory.CreateClientFor(await _factory.OwnerOfAsync(office));

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/admin/commission")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/api/admin/commission")).StatusCode);
    }
}
