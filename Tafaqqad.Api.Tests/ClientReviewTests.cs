using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

[Collection(ApiCollection.Name)]
public class ClientReviewTests
{
    private readonly TafaqqadFactory _factory;

    public ClientReviewTests(TafaqqadFactory factory) => _factory = factory;

    private static string ReviewUrl(Guid bookingId) => $"/api/client/bookings/{bookingId}/review";

    private static async Task<string?> CodeOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString();
    }

    [Fact]
    public async Task Owner_can_review_a_completed_booking_and_the_office_rating_is_updated()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);

        var response = await _factory.CreateClientFor(client).PostAsJsonAsync(
            ReviewUrl(booking.Id), new { rating = 5, comment = "Very professional." });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var review = await _factory.QueryAsync(db => db.Reviews.AsNoTracking().SingleAsync(r => r.BookingId == booking.Id));
        Assert.Equal(5, review.Rating);
        Assert.Equal("Very professional.", review.Comment);

        var saved = await _factory.QueryAsync(db => db.Offices.AsNoTracking().SingleAsync(o => o.Id == office.Id));
        Assert.Equal(1, saved.RatingCount);
        Assert.Equal(5m, saved.RatingAvg);
    }

    [Fact]
    public async Task Reviewing_the_same_booking_twice_gives_409_ALREADY_REVIEWED()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);
        var http = _factory.CreateClientFor(client);

        var first = await http.PostAsJsonAsync(ReviewUrl(booking.Id), new { rating = 4 });
        var second = await http.PostAsJsonAsync(ReviewUrl(booking.Id), new { rating = 1 });

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("ALREADY_REVIEWED", await CodeOf(second));

        // the second attempt changed nothing
        var saved = await _factory.QueryAsync(db => db.Offices.AsNoTracking().SingleAsync(o => o.Id == office.Id));
        Assert.Equal(1, saved.RatingCount);
        Assert.Equal(4m, saved.RatingAvg);
    }

    [Fact]
    public async Task A_booking_that_is_not_completed_gives_409_NOT_COMPLETED()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.Paid);

        var response = await _factory.CreateClientFor(client).PostAsJsonAsync(ReviewUrl(booking.Id), new { rating = 5 });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("NOT_COMPLETED", await CodeOf(response));
    }

    [Fact]
    public async Task Another_clients_booking_gives_404_and_nothing_is_saved()
    {
        var owner = await _factory.AddClientAsync("Owner Client");
        var stranger = await _factory.AddClientAsync("Other Client");
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(owner, office, BookingStatus.Completed);

        var response = await _factory.CreateClientFor(stranger).PostAsJsonAsync(ReviewUrl(booking.Id), new { rating = 1 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var count = await _factory.QueryAsync(db => db.Reviews.CountAsync(r => r.BookingId == booking.Id));
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Review_without_a_token_gives_401()
    {
        var anonymous = _factory.CreateClient();

        var response = await anonymous.PostAsJsonAsync(ReviewUrl(Guid.NewGuid()), new { rating = 5 });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task A_rating_outside_1_to_5_gives_400(int rating)
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);

        var response = await _factory.CreateClientFor(client).PostAsJsonAsync(ReviewUrl(booking.Id), new { rating });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var count = await _factory.QueryAsync(db => db.Reviews.CountAsync(r => r.BookingId == booking.Id));
        Assert.Equal(0, count);
    }

    [Theory]
    [InlineData("Anonymous", null)]
    [InlineData("FirstName", "Sara")]
    [InlineData("FullName", "Sara Ahmad")]
    public async Task The_reviewer_name_follows_the_chosen_display(string nameDisplay, string? expectedName)
    {
        var client = await _factory.AddClientAsync("Sara Ahmad");
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);

        var response = await _factory.CreateClientFor(client).PostAsJsonAsync(
            ReviewUrl(booking.Id), new { rating = 3, nameDisplay });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var review = await _factory.QueryAsync(db => db.Reviews.AsNoTracking().SingleAsync(r => r.BookingId == booking.Id));
        Assert.Equal(expectedName, review.ReviewerName);
    }

    [Fact]
    public async Task The_office_average_is_recomputed_across_reviews_from_different_clients()
    {
        var office = await _factory.AddOfficeAsync();
        var clientA = await _factory.AddClientAsync("Client A");
        var clientB = await _factory.AddClientAsync("Client B");
        var bookingA = await _factory.AddBookingAsync(clientA, office, BookingStatus.Completed);
        var bookingB = await _factory.AddBookingAsync(clientB, office, BookingStatus.Completed);

        var a = await _factory.CreateClientFor(clientA).PostAsJsonAsync(ReviewUrl(bookingA.Id), new { rating = 5 });
        var b = await _factory.CreateClientFor(clientB).PostAsJsonAsync(ReviewUrl(bookingB.Id), new { rating = 4 });

        Assert.Equal(HttpStatusCode.Created, a.StatusCode);
        Assert.Equal(HttpStatusCode.Created, b.StatusCode);
        var saved = await _factory.QueryAsync(db => db.Offices.AsNoTracking().SingleAsync(o => o.Id == office.Id));
        Assert.Equal(2, saved.RatingCount);
        Assert.Equal(4.5m, saved.RatingAvg);
    }

    [Fact]
    public async Task Booking_details_show_canReview_until_the_review_is_sent()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);
        var http = _factory.CreateClientFor(client);

        async Task<bool> CanReview()
        {
            var response = await http.GetAsync($"/api/client/bookings/{booking.Id}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("canReview").GetBoolean();
        }

        Assert.True(await CanReview());
        await http.PostAsJsonAsync(ReviewUrl(booking.Id), new { rating = 5 });
        Assert.False(await CanReview());
    }
}