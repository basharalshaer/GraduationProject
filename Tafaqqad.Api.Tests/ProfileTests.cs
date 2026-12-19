using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Tests;

[Collection(ApiCollection.Name)]
public class ProfileTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private readonly TafaqqadFactory _factory;

    public ProfileTests(TafaqqadFactory factory) => _factory = factory;

    private static MultipartFormDataContent PngForm(string contentType = "image/png", byte[]? bytes = null)
    {
        var file = new ByteArrayContent(bytes ?? Png);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return new MultipartFormDataContent { { file, "File", "me.png" } };
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task Profile_requires_a_login()
    {
        var response = await _factory.CreateClient().GetAsync("/api/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Any_role_can_edit_name_nickname_phone_and_bio()
    {
        var user = await _factory.AddUserAsync(UserRole.Engineer, "Old Name");
        var http = _factory.CreateClientFor(user);

        var response = await http.PutAsJsonAsync("/api/profile",
            new { fullName = "  New Name ", nickname = "Nick", phone = "0791234567", bio = "About me" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var saved = await _factory.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id));
        Assert.Equal("New Name", saved.FullName);
        Assert.Equal("Nick", saved.Nickname);
        Assert.Equal("0791234567", saved.Phone);
        Assert.Equal("About me", saved.Bio);
        Assert.Equal(user.Email, saved.Email);   // the email never changes here

        // empty optional fields are stored as null
        await http.PutAsJsonAsync("/api/profile", new { fullName = "New Name", nickname = " ", phone = "", bio = "" });
        saved = await _factory.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id));
        Assert.Null(saved.Nickname);
        Assert.Null(saved.Bio);
    }

    [Fact]
    public async Task Avatar_can_be_uploaded_read_replaced_and_removed()
    {
        var user = await _factory.AddClientAsync();
        var http = _factory.CreateClientFor(user);

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/profile/avatar")).StatusCode);

        var upload = await http.PutAsync("/api/profile/avatar", PngForm());
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        Assert.True((await Json(upload)).GetProperty("hasAvatar").GetBoolean());

        var read = await http.GetAsync("/api/profile/avatar");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("image/png", read.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Png, await read.Content.ReadAsByteArrayAsync());

        var first = (await _factory.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id))).AvatarUrl;
        Assert.Equal(HttpStatusCode.OK, (await http.PutAsync("/api/profile/avatar", PngForm())).StatusCode);
        var second = (await _factory.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id))).AvatarUrl;
        Assert.NotEqual(first, second);   // replaced

        var removed = await http.DeleteAsync("/api/profile/avatar");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.False((await Json(removed)).GetProperty("hasAvatar").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/profile/avatar")).StatusCode);
    }

    [Fact]
    public async Task Avatar_must_be_a_real_image_under_2_MB()
    {
        var http = _factory.CreateClientFor(await _factory.AddClientAsync());

        var notImage = await http.PutAsync("/api/profile/avatar", PngForm("image/png", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }));
        Assert.Equal(HttpStatusCode.BadRequest, notImage.StatusCode);
        Assert.Equal("NOT_AN_IMAGE", (await Json(notImage)).GetProperty("code").GetString());

        var big = new byte[3 * 1024 * 1024];
        Png.CopyTo(big, 0);
        var tooBig = await http.PutAsync("/api/profile/avatar", PngForm("image/png", big));
        Assert.True(tooBig.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task Password_change_needs_the_current_password()
    {
        var user = await _factory.AddClientAsync();
        var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<User>();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Tafaqqad.Api.Data.AppDbContext>();
            var row = await db.Users.SingleAsync(u => u.Id == user.Id);
            row.PasswordHash = hasher.HashPassword(row, "OldPass123");
            await db.SaveChangesAsync();
        }
        var http = _factory.CreateClientFor(user);

        var wrong = await http.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = "nope", newPassword = "NewPass123" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("WRONG_PASSWORD", (await Json(wrong)).GetProperty("code").GetString());

        var same = await http.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = "OldPass123", newPassword = "OldPass123" });
        Assert.Equal("SAME_PASSWORD", (await Json(same)).GetProperty("code").GetString());

        var weak = await http.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = "OldPass123", newPassword = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        var ok = await http.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = "OldPass123", newPassword = "NewPass123" });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);

        var login = await _factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = "NewPass123" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Client_favorites_add_list_remove_and_only_for_active_offices()
    {
        var client = await _factory.AddClientAsync();
        var active = await _factory.AddOfficeAsync();
        var suspended = await _factory.AddOfficeAsync(OfficeStatus.Suspended);
        var http = _factory.CreateClientFor(client);

        Assert.Equal(HttpStatusCode.NoContent, (await http.PutAsync($"/api/client/favorites/{active.Id}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.PutAsync($"/api/client/favorites/{active.Id}", null)).StatusCode);   // repeat is fine
        Assert.Equal(HttpStatusCode.NotFound, (await http.PutAsync($"/api/client/favorites/{suspended.Id}", null)).StatusCode);

        var list = await Json(await http.GetAsync("/api/client/favorites"));
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal(active.Id, list[0].GetProperty("id").GetGuid());

        // another client has their own list
        var other = _factory.CreateClientFor(await _factory.AddClientAsync());
        Assert.Equal(0, (await Json(await other.GetAsync("/api/client/favorites"))).GetArrayLength());

        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync($"/api/client/favorites/{active.Id}")).StatusCode);
        Assert.Equal(0, (await Json(await http.GetAsync("/api/client/favorites"))).GetArrayLength());

        // offices and engineers have no favorites
        var office = _factory.CreateClientFor(await _factory.AddUserAsync(UserRole.Office, "Owner"));
        Assert.Equal(HttpStatusCode.Forbidden, (await office.GetAsync("/api/client/favorites")).StatusCode);
    }

    [Fact]
    public async Task Client_can_list_their_own_reviews()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.Completed);
        var http = _factory.CreateClientFor(client);

        Assert.Equal(0, (await Json(await http.GetAsync("/api/client/reviews"))).GetArrayLength());

        var created = await http.PostAsJsonAsync($"/api/client/bookings/{booking.Id}/review", new { rating = 4, comment = "Good" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var list = await Json(await http.GetAsync("/api/client/reviews"));
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal(4, list[0].GetProperty("rating").GetInt32());
        Assert.Equal(office.Name, list[0].GetProperty("officeName").GetString());
    }
}
