using System.Net.Http.Headers;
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

    /// An active office with its own owner account.
    public static async Task<Office> AddOfficeAsync(this TafaqqadFactory factory)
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
            Status = OfficeStatus.Active
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        return office;
    }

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