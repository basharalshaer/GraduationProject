using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Tafaqqad.Api.Tests;

[Collection(ApiCollection.Name)]
public class AdminReviewTests
{
    private const string BadComment = "This office is terrible and rude.";

    private readonly TafaqqadFactory _factory;

    public AdminReviewTests(TafaqqadFactory factory) => _factory = factory;

    private static string HideUrl(Guid reviewId) => $"/api/admin/reviews/{reviewId}/hide-comment";

    private async Task<HttpClient> AdminHttpAsync() => _factory.CreateClientFor(await _factory.GetAdminAsync());

    private static async Task<string?> CodeOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString();
    }

    [Fact]
    public async Task Hiding_a_comment_keeps_the_stars_writes_an_audit_row_and_emails_both_sides()
    {
        var client = await _factory.AddClientAsync("Sara Ahmad");
        var office = await _factory.AddOfficeAsync();
        var owner = await _factory.OwnerOfAsync(office);
        var review = await _factory.AddReviewAsync(client, office, 4, BadComment, "FullName");
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync(HideUrl(review.Id), new { reason = "Contains an insult" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            Assert.True(json.RootElement.GetProperty("commentHidden").GetBoolean());
            Assert.True(json.RootElement.GetProperty("clientEmailSent").GetBoolean());
            Assert.True(json.RootElement.GetProperty("officeEmailSent").GetBoolean());
        }

        // the comment is gone, the stars and the office rating stay
        var saved = await _factory.QueryAsync(db => db.Reviews.AsNoTracking().SingleAsync(r => r.Id == review.Id));
        Assert.Null(saved.Comment);
        Assert.Equal(4, saved.Rating);
        var savedOffice = await _factory.QueryAsync(db => db.Offices.AsNoTracking().SingleAsync(o => o.Id == office.Id));
        Assert.Equal(1, savedOffice.RatingCount);
        Assert.Equal(4m, savedOffice.RatingAvg);

        // one audit row with the old comment and the reason
        var audit = await _factory.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "ReviewCommentHidden" && a.OfficeId == office.Id).ToListAsync());
        var row = Assert.Single(audit);
        Assert.Equal(BadComment, row.OldValue);
        Assert.Equal($"{review.Id}: Contains an insult", row.NewValue);

        // both sides got an email, and the office never learns who the client is
        Assert.Single(_factory.Emails.SentTo(client.Email));
        var officeMail = Assert.Single(_factory.Emails.SentTo(owner.Email));
        Assert.DoesNotContain("Sara Ahmad", officeMail.Subject + officeMail.Body);
        Assert.DoesNotContain(client.Email, officeMail.Subject + officeMail.Body);
    }

    [Fact]
    public async Task Hiding_the_same_comment_twice_gives_409_NO_COMMENT_and_no_second_audit_row()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var review = await _factory.AddReviewAsync(client, office, 2, BadComment);
        var admin = await AdminHttpAsync();

        var first = await admin.PostAsJsonAsync(HideUrl(review.Id), new { reason = "Contains an insult" });
        var second = await admin.PostAsJsonAsync(HideUrl(review.Id), new { reason = "Contains an insult" });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("NO_COMMENT", await CodeOf(second));
        var rows = await _factory.QueryAsync(db => db.AuditLogs
            .CountAsync(a => a.Action == "ReviewCommentHidden" && a.OfficeId == office.Id));
        Assert.Equal(1, rows);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    public async Task A_missing_or_too_short_reason_gives_400_and_the_comment_stays(string reason)
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var review = await _factory.AddReviewAsync(client, office, 3, BadComment);
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync(HideUrl(review.Id), new { reason });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var saved = await _factory.QueryAsync(db => db.Reviews.AsNoTracking().SingleAsync(r => r.Id == review.Id));
        Assert.Equal(BadComment, saved.Comment);
    }

    [Fact]
    public async Task Only_an_admin_can_hide_a_comment()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var owner = await _factory.OwnerOfAsync(office);
        var review = await _factory.AddReviewAsync(client, office, 3, BadComment);
        var body = new { reason = "Contains an insult" };

        var asClient = await _factory.CreateClientFor(client).PostAsJsonAsync(HideUrl(review.Id), body);
        var asOffice = await _factory.CreateClientFor(owner).PostAsJsonAsync(HideUrl(review.Id), body);

        Assert.Equal(HttpStatusCode.Forbidden, asClient.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asOffice.StatusCode);
        var saved = await _factory.QueryAsync(db => db.Reviews.AsNoTracking().SingleAsync(r => r.Id == review.Id));
        Assert.Equal(BadComment, saved.Comment);
    }

    [Fact]
    public async Task Hiding_without_a_token_gives_401()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync(
            HideUrl(Guid.NewGuid()), new { reason = "Contains an insult" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Hiding_an_unknown_review_gives_404()
    {
        var admin = await AdminHttpAsync();

        var response = await admin.PostAsJsonAsync(HideUrl(Guid.NewGuid()), new { reason = "Contains an insult" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_admin_list_can_be_filtered_by_office_and_by_having_a_comment()
    {
        var clientA = await _factory.AddClientAsync("Client A");
        var clientB = await _factory.AddClientAsync("Client B");
        var office = await _factory.AddOfficeAsync();
        var withComment = await _factory.AddReviewAsync(clientA, office, 5, "Nice work.");
        await _factory.AddReviewAsync(clientB, office, 3);           // stars only
        var admin = await AdminHttpAsync();

        var response = await admin.GetAsync($"/api/admin/reviews?officeId={office.Id}&hasComment=true");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
        var item = json.RootElement.GetProperty("items")[0];
        Assert.Equal(withComment.Id, item.GetProperty("id").GetGuid());
        Assert.Equal(clientA.Email, item.GetProperty("clientEmail").GetString());
    }

    [Fact]
    public async Task A_hidden_comment_disappears_from_the_public_list_but_the_stars_stay()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var review = await _factory.AddReviewAsync(client, office, 2, BadComment);
        var admin = await AdminHttpAsync();
        var publicClient = _factory.CreateClient();

        await admin.PostAsJsonAsync(HideUrl(review.Id), new { reason = "Contains an insult" });
        var response = await publicClient.GetAsync($"/api/offices/{office.Id}/reviews");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(BadComment, text);
        using var json = JsonDocument.Parse(text);
        Assert.Equal(1, json.RootElement.GetProperty("ratingCount").GetInt32());
        var item = json.RootElement.GetProperty("items")[0];
        Assert.Equal(2, item.GetProperty("rating").GetInt32());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("comment").ValueKind);
    }
}
