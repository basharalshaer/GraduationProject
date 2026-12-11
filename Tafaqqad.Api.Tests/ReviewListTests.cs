using System.Net;
using System.Text.Json;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

[Collection(ApiCollection.Name)]
public class ReviewListTests
{
    private readonly TafaqqadFactory _factory;

    public ReviewListTests(TafaqqadFactory factory) => _factory = factory;

    [Fact]
    public async Task The_public_list_shows_names_and_stars_but_never_internal_ids()
    {
        var named = await _factory.AddClientAsync("Sara Ahmad");
        var anonymous = await _factory.AddClientAsync("Omar Hassan");
        var office = await _factory.AddOfficeAsync();
        var first = await _factory.AddReviewAsync(named, office, 5, "Great work.", "FirstName");
        var second = await _factory.AddReviewAsync(anonymous, office, 3);

        var response = await _factory.CreateClient().GetAsync($"/api/offices/{office.Id}/reviews");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);
        Assert.Equal(2, json.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(2, json.RootElement.GetProperty("ratingCount").GetInt32());
        Assert.Equal(4m, json.RootElement.GetProperty("ratingAvg").GetDecimal());

        var names = json.RootElement.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("reviewerName").GetString()).ToList();
        Assert.Contains("Sara", names);
        Assert.Contains(null, names);

        // nothing that could identify the anonymous client
        foreach (var secret in new[]
                 { first.BookingId.ToString(), second.BookingId.ToString(), named.Id.ToString(),
                   anonymous.Id.ToString(), anonymous.Email, "Omar" })
            Assert.DoesNotContain(secret, text);
    }

    [Fact]
    public async Task The_public_list_of_an_office_that_is_not_active_gives_404()
    {
        var office = await _factory.AddOfficeAsync(OfficeStatus.Suspended);

        var response = await _factory.CreateClient().GetAsync($"/api/offices/{office.Id}/reviews");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_public_page_size_is_limited_to_50()
    {
        var office = await _factory.AddOfficeAsync();

        var response = await _factory.CreateClient().GetAsync($"/api/offices/{office.Id}/reviews?pageSize=1000");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(50, json.RootElement.GetProperty("pageSize").GetInt32());
    }

    [Fact]
    public async Task An_office_sees_only_its_own_reviews_and_no_client_or_booking_ids()
    {
        var client = await _factory.AddClientAsync("Sara Ahmad");
        var office = await _factory.AddOfficeAsync();
        var otherOffice = await _factory.AddOfficeAsync();
        var owner = await _factory.OwnerOfAsync(office);
        var mine = await _factory.AddReviewAsync(client, office, 5, "Great work.");
        await _factory.AddReviewAsync(client, otherOffice, 1, "Not for this office.");

        var response = await _factory.CreateClientFor(owner).GetAsync("/api/office/reviews");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);
        Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
        Assert.DoesNotContain("Not for this office.", text);
        Assert.DoesNotContain(mine.BookingId.ToString(), text);
        Assert.DoesNotContain(client.Id.ToString(), text);
        Assert.DoesNotContain(client.Email, text);
    }

    [Fact]
    public async Task A_client_cannot_open_the_office_review_list()
    {
        var client = await _factory.AddClientAsync();

        var response = await _factory.CreateClientFor(client).GetAsync("/api/office/reviews");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
