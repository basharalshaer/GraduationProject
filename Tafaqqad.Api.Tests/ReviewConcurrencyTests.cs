using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

/// Requests that arrive at the same moment. These are the cases the app lock and the unique index exist for.
[Collection(ApiCollection.Name)]
public class ReviewConcurrencyTests
{
    private readonly TafaqqadFactory _factory;

    public ReviewConcurrencyTests(TafaqqadFactory factory) => _factory = factory;

    [Fact]
    public async Task Two_reviews_for_the_same_booking_at_the_same_time_save_only_one()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);
        var url = $"/api/client/bookings/{booking.Id}/review";

        // two browser tabs of the same client, both click "send" together
        var tabA = _factory.CreateClientFor(client);
        var tabB = _factory.CreateClientFor(client);
        var responses = await Task.WhenAll(
            tabA.PostAsJsonAsync(url, new { rating = 5 }),
            tabB.PostAsJsonAsync(url, new { rating = 1 }));

        var statuses = responses.Select(r => r.StatusCode).OrderBy(s => (int)s).ToList();
        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }, statuses);

        // the loser got a clear answer, not a 500
        var loser = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        using (var json = JsonDocument.Parse(await loser.Content.ReadAsStringAsync()))
        {
            var code = json.RootElement.GetProperty("code").GetString();
            Assert.Contains(code, new[] { "ALREADY_REVIEWED", "REVIEW_BUSY" });
        }

        // exactly one review, and the office counts it once
        var reviews = await _factory.QueryAsync(db => db.Reviews.AsNoTracking()
            .Where(r => r.BookingId == booking.Id).ToListAsync());
        var saved = Assert.Single(reviews);
        var savedOffice = await _factory.QueryAsync(db => db.Offices.AsNoTracking().SingleAsync(o => o.Id == office.Id));
        Assert.Equal(1, savedOffice.RatingCount);
        Assert.Equal((decimal)saved.Rating, savedOffice.RatingAvg);
    }

    [Fact]
    public async Task Many_clients_reviewing_one_office_together_do_not_lose_any_rating()
    {
        var office = await _factory.AddOfficeAsync();
        var ratings = new[] { 1, 2, 3, 4, 5, 5, 4, 4 };          // sum 28, average exactly 3.5

        var requests = new List<Task<HttpResponseMessage>>();
        foreach (var rating in ratings)
        {
            var client = await _factory.AddClientAsync();
            var booking = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);
            var http = _factory.CreateClientFor(client);
            requests.Add(http.PostAsJsonAsync($"/api/client/bookings/{booking.Id}/review", new { rating }));
        }
        var responses = await Task.WhenAll(requests);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));

        // every review is counted: no lost update on the stored count and average
        var savedOffice = await _factory.QueryAsync(db => db.Offices.AsNoTracking().SingleAsync(o => o.Id == office.Id));
        Assert.Equal(ratings.Length, savedOffice.RatingCount);
        Assert.Equal(3.5m, savedOffice.RatingAvg);
        var rows = await _factory.QueryAsync(db => db.Reviews.CountAsync(r => r.OfficeId == office.Id));
        Assert.Equal(ratings.Length, rows);
    }
}
