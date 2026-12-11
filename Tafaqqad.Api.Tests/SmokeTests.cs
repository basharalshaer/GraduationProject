using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Tafaqqad.Api.Tests;

[Collection(ApiCollection.Name)]
public class SmokeTests
{
    private readonly HttpClient _client;

    public SmokeTests(TafaqqadFactory factory)
    {
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [Fact]
    public async Task Public_offices_list_is_open_and_empty_on_a_fresh_database()
    {
        var response = await _client.GetAsync("/api/offices");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(0, json.RootElement.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Seeded_admin_can_log_in()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login",
            new { email = TafaqqadFactory.AdminEmail, password = TafaqqadFactory.AdminPassword });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("token").GetString()));
    }

    [Fact]
    public async Task Admin_endpoints_refuse_a_request_without_a_token()
    {
        var response = await _client.GetAsync("/api/admin/offices");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}