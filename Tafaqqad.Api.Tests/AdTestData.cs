using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Infrastructure;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// Helpers for the ad tests. The images are really saved under Uploads/, so the tests remove them again.
public static class AdTestData
{
    public static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public static string FolderOf(AdRequest request) => $"ad-requests/{request.Id:N}";

    /// An ad request put straight into the database, with an image file (unless told otherwise).
    public static async Task<AdRequest> AddAdRequestAsync(
        this TafaqqadFactory factory, AdRequestStatus status = AdRequestStatus.Pending,
        string? company = null, bool withImage = true)
    {
        var id = Guid.NewGuid();
        var folder = $"ad-requests/{id:N}";

        using var scope = factory.Services.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        var imagePath = withImage ? await files.SaveBytesAsync(Png, folder, "image.png") : $"{folder}/image.png";

        var request = new AdRequest
        {
            Id = id,
            ReferenceNo = "ADR-T-" + Guid.NewGuid().ToString("N")[..12],
            CompanyName = company ?? "Fix It Co " + Guid.NewGuid().ToString("N")[..8],
            ContactName = "Omar",
            Email = $"ads-{Guid.NewGuid():N}@test.local",
            Phone = "0791234567",
            Description = "We fix leaks and damp walls.",
            ImagePath = imagePath,
            Status = status,
            CreatedAt = DateTime.UtcNow
        };
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AdRequests.Add(request);
        await db.SaveChangesAsync();
        return request;
    }

    public static void DeleteImages(this TafaqqadFactory factory, IEnumerable<string> folders)
    {
        using var scope = factory.Services.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IFileStorage>();
        foreach (var folder in folders) files.DeleteFolder(folder);
    }

    /// The ids of the report sections the app seeded, in their display order.
    public static Task<List<Guid>> SectionIdsAsync(this TafaqqadFactory factory) =>
        factory.QueryAsync(db => db.SectionTypes.AsNoTracking().OrderBy(t => t.SortOrder).Select(t => t.Id).ToListAsync());

    /// A last day (Jordan calendar) some days from today, as the text the API expects.
    public static string LastDay(int daysFromToday) =>
        JordanClock.Today.AddDays(daysFromToday).ToString("yyyy-MM-dd");
}