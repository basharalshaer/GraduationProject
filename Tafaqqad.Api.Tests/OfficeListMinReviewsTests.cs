using System.Net;
using System.Text.Json;

namespace Tafaqqad.Api.Tests;

[Collection(ApiCollection.Name)]
public class OfficeListMinReviewsTests
{
    private readonly TafaqqadFactory _factory;

    public OfficeListMinReviewsTests(TafaqqadFactory factory) => _factory = factory;

    /// How many offices the public list returns for this exact office name (the name makes the check independent of other tests).
    private async Task<int> TotalAsync(string officeName, string extraQuery)
    {
        var url = $"/api/offices?search={Uri.EscapeDataString(officeName)}{extraQuery}";
        var response = await _factory.CreateClient().GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("total").GetInt32();
    }

    [Fact]
    public async Task Min_reviews_hides_offices_with_too_few_reviews()
    {
        var few = await _factory.AddOfficeAsync();
        var many = await _factory.AddOfficeAsync();
        await _factory.AddReviewAsync(await _factory.AddClientAsync(), few, 5);
        for (var i = 0; i < 3; i++)
            await _factory.AddReviewAsync(await _factory.AddClientAsync(), many, 4);

        Assert.Equal(1, await TotalAsync(few.Name, ""));                  // no limit: still listed
        Assert.Equal(0, await TotalAsync(few.Name, "&minReviews=3"));     // 1 review: hidden
        Assert.Equal(1, await TotalAsync(many.Name, "&minReviews=3"));    // 3 reviews: shown
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    public async Task Min_reviews_of_zero_or_less_changes_nothing(string value)
    {
        var office = await _factory.AddOfficeAsync();

        Assert.Equal(1, await TotalAsync(office.Name, $"&minReviews={value}"));
    }
}