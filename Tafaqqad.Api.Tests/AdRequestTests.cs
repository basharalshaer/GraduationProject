using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// AD2: a maintenance company applies to advertise (public form, no account).
[Collection(ApiCollection.Name)]
public class AdRequestTests
{
    private static int _ipCounter;
    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private readonly TafaqqadFactory _factory;

    public AdRequestTests(TafaqqadFactory factory) => _factory = factory;

    // Every client gets its own IP, so the "public-form" limit (5 an hour per IP) is counted per test
    private HttpClient NewClient()
    {
        var n = Interlocked.Increment(ref _ipCounter);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TafaqqadFactory.TestIpHeader, $"10.20.{n / 250}.{n % 250 + 1}");
        return client;
    }

    private static string NewEmail() => $"ads-{Guid.NewGuid():N}@test.local";

    private static MultipartFormDataContent Form(
        string email, string? phone = "0791234567", string? website = null,
        string description = "We fix leaks and damp walls.", byte[]? image = null,
        string imageName = "ad.jpg", bool withImage = true)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent("Fix It Co"), "CompanyName" },
            { new StringContent("Omar"), "ContactName" },
            { new StringContent(email), "Email" },
            { new StringContent(description), "Description" }
        };
        if (phone is not null) form.Add(new StringContent(phone), "Phone");
        if (website is not null) form.Add(new StringContent(website), "WebsiteUrl");
        if (withImage)
        {
            var file = new ByteArrayContent(image ?? Jpeg);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(file, "Image", imageName);
        }
        return form;
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    // The tests really save the image under Uploads/, so remove it again
    private async Task CleanUpImagesAsync(params string[] emails)
    {
        var lower = emails.Select(e => e.ToLowerInvariant()).ToList();
        var paths = await _factory.QueryAsync(db => db.AdRequests.AsNoTracking()
            .Where(r => lower.Contains(r.Email)).Select(r => r.ImagePath).ToListAsync());

        using var scope = _factory.Services.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        foreach (var path in paths) files.DeleteFolder(path[..path.LastIndexOf('/')]);
    }

    [Fact]
    public async Task A_valid_request_is_saved_as_pending_and_the_company_gets_an_email()
    {
        var email = "Ads-" + Guid.NewGuid().ToString("N") + "@Test.Local";

        var response = await NewClient().PostAsync("/api/ad-requests", Form(email, phone: "0791 234-567"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Matches(@"^ADR-\d{4}-\d{4}$", json.RootElement.GetProperty("referenceNo").GetString()!);

        var row = await _factory.QueryAsync(db => db.AdRequests.AsNoTracking()
            .SingleAsync(r => r.Email == email.ToLowerInvariant()));
        Assert.Equal(AdRequestStatus.Pending, row.Status);
        Assert.Equal("0791234567", row.Phone);
        Assert.Null(row.WebsiteUrl);
        Assert.StartsWith("ad-requests/", row.ImagePath);

        using (var scope = _factory.Services.CreateScope())
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IFileStorage>().ResolvePath(row.ImagePath));

        Assert.Single(_factory.Emails.SentTo(email));

        await CleanUpImagesAsync(email);
    }

    [Fact]
    public async Task A_website_link_alone_is_enough()
    {
        var email = NewEmail();

        var response = await NewClient().PostAsync("/api/ad-requests",
            Form(email, phone: null, website: "https://fixit.example.com/about"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var row = await _factory.QueryAsync(db => db.AdRequests.AsNoTracking().SingleAsync(r => r.Email == email));
        Assert.Null(row.Phone);
        Assert.Equal("https://fixit.example.com/about", row.WebsiteUrl);

        await CleanUpImagesAsync(email);
    }

    [Fact]
    public async Task Without_a_phone_or_a_website_the_request_is_refused()
    {
        var response = await NewClient().PostAsync("/api/ad-requests", Form(NewEmail(), phone: null, website: null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("CONTACT_REQUIRED", await CodeOf(response));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("12345")]
    [InlineData("+96279123456789012345")]
    public async Task A_phone_number_that_is_not_valid_is_refused(string phone)
    {
        var response = await NewClient().PostAsync("/api/ad-requests", Form(NewEmail(), phone: phone));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_PHONE", await CodeOf(response));
    }

    [Theory]
    [InlineData("http://fixit.example.com")]                // not https
    [InlineData("javascript:alert(1)")]                     // would run code when the button is clicked
    [InlineData("fixit.example.com")]                       // not a full link
    [InlineData("https://google.com@evil.example")]         // looks like google.com but goes to evil.example
    [InlineData("https://localhost")]                       // not a public site
    public async Task A_website_link_that_is_not_a_safe_https_link_is_refused(string website)
    {
        var response = await NewClient().PostAsync("/api/ad-requests",
            Form(NewEmail(), phone: null, website: website));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_WEBSITE", await CodeOf(response));
    }

    [Fact]
    public async Task A_request_without_an_image_is_refused()
    {
        var response = await NewClient().PostAsync("/api/ad-requests", Form(NewEmail(), withImage: false));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_file_that_is_not_a_real_JPG_or_PNG_is_refused()
    {
        var big = new byte[5 * 1024 * 1024 + 1];
        Jpeg.CopyTo(big, 0);

        var cases = new (byte[] Bytes, string Name)[]
        {
            (System.Text.Encoding.UTF8.GetBytes("this is not an image"), "ad.jpg"),   // text with an image name
            (Png, "ad.jpg"),                                                          // a PNG renamed to .jpg
            (Jpeg, "ad.pdf"),                                                         // an extension that is not allowed
            (Jpeg, "ad.gif"),
            (big, "ad.jpg")                                                           // a real JPG header, but over 5 MB
        };

        foreach (var (bytes, name) in cases)
        {
            var response = await NewClient().PostAsync("/api/ad-requests",
                Form(NewEmail(), image: bytes, imageName: name));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("INVALID_IMAGE", await CodeOf(response));
        }
    }

    [Fact]
    public async Task A_description_over_300_characters_is_refused()
    {
        var response = await NewClient().PostAsync("/api/ad-requests",
            Form(NewEmail(), description: new string('a', 301)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_description_is_saved_as_one_line_of_plain_text()
    {
        var email = NewEmail();

        var response = await NewClient().PostAsync("/api/ad-requests",
            Form(email, description: "Line one\r\n\r\n  <b>line</b>   two"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var row = await _factory.QueryAsync(db => db.AdRequests.AsNoTracking().SingleAsync(r => r.Email == email));
        Assert.Equal("Line one <b>line</b> two", row.Description);   // the page shows it as text, never as HTML

        await CleanUpImagesAsync(email);
    }

    [Fact]
    public async Task A_second_open_request_with_the_same_email_is_refused_until_the_first_is_decided()
    {
        var email = NewEmail();
        var client = NewClient();

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/ad-requests", Form(email))).StatusCode);

        var second = await client.PostAsync("/api/ad-requests", Form(email));
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("REQUEST_ALREADY_OPEN", await CodeOf(second));

        await _factory.QueryAsync(async db =>
        {
            await db.AdRequests.Where(r => r.Email == email)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, AdRequestStatus.Rejected));
            return 0;
        });

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/ad-requests", Form(email))).StatusCode);

        await CleanUpImagesAsync(email);
    }

    [Fact]
    public async Task The_public_form_limit_stops_the_sixth_request_from_the_same_ip()
    {
        var client = NewClient();
        var emails = new List<string>();

        for (var i = 1; i <= 5; i++)
        {
            emails.Add(NewEmail());
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/ad-requests", Form(emails[^1]))).StatusCode);
        }

        var sixth = await client.PostAsync("/api/ad-requests", Form(NewEmail()));
        Assert.Equal(HttpStatusCode.TooManyRequests, sixth.StatusCode);

        await CleanUpImagesAsync(emails.ToArray());
    }
}