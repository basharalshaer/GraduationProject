using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// Task 7: 5 wrong passwords in a row lock the email for 15 minutes.
[Collection(ApiCollection.Name)]
public class LoginLockoutTests
{
    private const string Right = "RightPass1";
    private const string Wrong = "WrongPass1";
    private static int _ip;
    private readonly TafaqqadFactory _factory;

    public LoginLockoutTests(TafaqqadFactory factory) => _factory = factory;

    private async Task<string> AddUserWithPasswordAsync()
    {
        var user = await _factory.AddClientAsync();
        await _factory.QueryAsync(async db =>
        {
            var saved = await db.Users.SingleAsync(u => u.Id == user.Id);
            saved.PasswordHash = new PasswordHasher<User>().HashPassword(saved, Right);
            await db.SaveChangesAsync();
            return 0;
        });
        return user.Email;
    }

    /// Every request comes from another IP, like a distributed attack: the per-IP rate limit never helps.
    private async Task<HttpResponseMessage> PostAsync(string url, object body)
    {
        var n = Interlocked.Increment(ref _ip);
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add(TafaqqadFactory.TestIpHeader, $"10.77.{n / 250}.{n % 250 + 1}");
        return await _factory.CreateClient().SendAsync(request);
    }

    private Task<HttpResponseMessage> LoginAsync(string email, string password) =>
        PostAsync("/api/auth/login", new { email, password });

    private async Task FailAsync(string email, int times)
    {
        for (var i = 0; i < times; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(email, Wrong)).StatusCode);
    }

    private static async Task AssertLockedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ACCOUNT_LOCKED", json.GetProperty("code").GetString());
        Assert.InRange(json.GetProperty("retryAfterSeconds").GetInt32(), 1, LoginGuard.LockMinutes * 60);
    }

    [Fact]
    public async Task The_fifth_wrong_password_locks_the_account_even_for_the_right_one()
    {
        var email = await AddUserWithPasswordAsync();
        var other = await AddUserWithPasswordAsync();

        await FailAsync(email, 4);
        await AssertLockedAsync(await LoginAsync(email, Wrong));
        await AssertLockedAsync(await LoginAsync(email, Right));

        // Only this account is locked
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(other, Right)).StatusCode);
    }

    [Fact]
    public async Task An_email_with_no_account_gets_the_same_answers()
    {
        var email = $"nobody-{Guid.NewGuid():N}@tests.local";

        await FailAsync(email, 4);
        await AssertLockedAsync(await LoginAsync(email, Wrong));
    }

    [Fact]
    public async Task The_lock_ends_by_itself_and_the_count_starts_again()
    {
        var email = await AddUserWithPasswordAsync();
        await FailAsync(email, 4);
        await AssertLockedAsync(await LoginAsync(email, Wrong));

        // 15 minutes later
        var key = LoginGuard.KeyFor(email);
        await _factory.QueryAsync(db => db.LoginThrottles.Where(t => t.EmailHash == key)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.LockedUntil, DateTime.UtcNow.AddSeconds(-1))));

        await FailAsync(email, 1);      // one new mistake doesn't lock it again
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email, Right)).StatusCode);
    }

    [Fact]
    public async Task A_successful_login_forgets_the_mistakes()
    {
        var email = await AddUserWithPasswordAsync();

        await FailAsync(email, 4);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email, Right)).StatusCode);
        await FailAsync(email, 4);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email, Right)).StatusCode);
    }

    [Fact]
    public async Task Resetting_the_password_opens_the_lock()
    {
        var email = await AddUserWithPasswordAsync();
        await FailAsync(email, 4);
        await AssertLockedAsync(await LoginAsync(email, Wrong));

        await PostAsync("/api/auth/forgot-password", new { email });
        var body = _factory.Emails.SentTo(email).Last().Body;
        var token = Uri.UnescapeDataString(body[(body.IndexOf("token=", StringComparison.Ordinal) + 6)..].Trim());
        var reset = await PostAsync("/api/auth/reset-password", new { token, password = "BrandNew1" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email, "BrandNew1")).StatusCode);
    }

    [Fact]
    public async Task Parallel_guesses_cannot_get_past_the_limit()
    {
        var email = await AddUserWithPasswordAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 15).Select(_ => LoginAsync(email, Wrong)));

        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
        Assert.Equal(11, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
    }
}
