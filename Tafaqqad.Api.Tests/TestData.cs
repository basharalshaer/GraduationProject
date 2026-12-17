using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// Helpers that put test data straight into the database and build logged-in HTTP clients.
/// Every value that must be unique (email, license) is random, so tests never collide.
public static class TestData
{
    // S2: a real 1×1 PNG, so the seal passes the magic-byte check and the PDF can draw it
    private static readonly byte[] TinySealPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
    public static async Task<User> AddUserAsync(this TafaqqadFactory factory, UserRole role, string fullName)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Role = role,
            Email = $"{role}-{Guid.NewGuid():N}@tests.local".ToLowerInvariant(),
            FullName = fullName,
            Status = UserStatus.Active,
            EmailVerifiedAt = DateTime.UtcNow
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    public static Task<User> AddClientAsync(this TafaqqadFactory factory, string fullName = "Sara Ahmad") =>
        factory.AddUserAsync(UserRole.Client, fullName);

    /// The admin account the app seeded when it started.
    public static Task<User> GetAdminAsync(this TafaqqadFactory factory) =>
        factory.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == TafaqqadFactory.AdminEmail));

    /// An office with its own owner account (active unless told otherwise).
    public static async Task<Office> AddOfficeAsync(
        this TafaqqadFactory factory, OfficeStatus status = OfficeStatus.Active)
    {
        var owner = await factory.AddUserAsync(UserRole.Office, "Office Owner");
        var office = new Office
        {
            Id = Guid.NewGuid(),
            OwnerUserId = owner.Id,
            Name = $"Test Office {Guid.NewGuid():N}"[..24],
            LicenseNo = "LIC-" + Guid.NewGuid().ToString("N")[..12],
            City = "Amman",
            DailyCapacity = 5,
            Status = status
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // S2: every test office has a seal, like a real live office
        var files = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        office.SealUrl = await files.SaveBytesAsync(TinySealPng, $"offices/{office.Id}/seal", "seal.png");

        db.Offices.Add(office);
        await db.SaveChangesAsync();
        return office;
    }

    public static Task<User> OwnerOfAsync(this TafaqqadFactory factory, Office office) =>
        factory.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == office.OwnerUserId));

    /// A booking (with its property) in the given status. Added directly, without going through the workflow.
    public static async Task<Booking> AddBookingAsync(
        this TafaqqadFactory factory, User client, Office office, BookingStatus status)
    {
        var property = new Property
        {
            Id = Guid.NewGuid(),
            ClientId = client.Id,
            Type = PropertyType.Apartment,
            AreaM2 = 100,
            Address = "Test street 1, Amman"
        };
        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            ClientId = client.Id,
            OfficeId = office.Id,
            PropertyId = property.Id,
            ScheduledDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            Status = status,
            InitialPrice = 50m
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Properties.Add(property);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking;
    }

    /// A completed booking plus a review sent through the real API (so the office rating is updated too).
    public static async Task<Review> AddReviewAsync(
        this TafaqqadFactory factory, User client, Office office, int rating,
        string? comment = null, string nameDisplay = "Anonymous")
    {
        var booking = await factory.AddBookingAsync(client, office, BookingStatus.Completed);
        var response = await factory.CreateClientFor(client).PostAsJsonAsync(
            $"/api/client/bookings/{booking.Id}/review", new { rating, comment, nameDisplay });
        response.EnsureSuccessStatusCode();
        return await factory.QueryAsync(db => db.Reviews.AsNoTracking().SingleAsync(r => r.BookingId == booking.Id));
    }

    /// An HTTP client that sends this user's token, made by the app's own token service (no login call).
    public static HttpClient CreateClientFor(this TafaqqadFactory factory, User user)
    {
        string token;
        using (var scope = factory.Services.CreateScope())
            token = scope.ServiceProvider.GetRequiredService<IJwtTokenService>().CreateToken(user);

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// Runs a read against the database, to check what the API really saved.
    public static async Task<T> QueryAsync<T>(this TafaqqadFactory factory, Func<AppDbContext, Task<T>> query)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await query(db);
    }
}
