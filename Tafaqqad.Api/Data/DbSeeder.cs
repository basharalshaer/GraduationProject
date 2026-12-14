using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Data;

public static class DbSeeder
{
    private static readonly Dictionary<string, string[]> Checklist = new()
    {
        ["الحالة الإنشائية"] = new[] { "الأساسات", "الأعمدة والجسور", "الجدران والتشققات", "الأسقف" },
        ["الكهرباء"] = new[] { "اللوحة الرئيسية", "التمديدات والأسلاك", "المقابس والمفاتيح", "التأريض", "الإنارة" },
        ["السباكة"] = new[] { "تسريب المياه", "ضغط المياه", "شبكة الصرف", "السخان والخزانات" },
        ["العزل والرطوبة"] = new[] { "عزل السطح", "رطوبة الجدران", "عزل الحمامات والمطابخ", "العزل حول النوافذ" },
        ["التشطيبات"] = new[] { "الأرضيات", "الدهان", "الأبواب والنوافذ", "تجهيزات المطبخ والحمامات" }
    };

    public static async Task SeedAsync(AppDbContext db, IConfiguration config)
    {
        // 1. Section types (used by the report score)
        if (!await db.SectionTypes.AnyAsync())
        {
            db.SectionTypes.AddRange(
                new SectionType { Id = Guid.NewGuid(), NameAr = "الحالة الإنشائية", Weight = 30, SortOrder = 1 },
                new SectionType { Id = Guid.NewGuid(), NameAr = "الكهرباء", Weight = 20, SortOrder = 2 },
                new SectionType { Id = Guid.NewGuid(), NameAr = "السباكة", Weight = 15, SortOrder = 3 },
                new SectionType { Id = Guid.NewGuid(), NameAr = "العزل والرطوبة", Weight = 20, SortOrder = 4 },
                new SectionType { Id = Guid.NewGuid(), NameAr = "التشطيبات", Weight = 15, SortOrder = 5 });
            await db.SaveChangesAsync();
        }

        // 2. The checklist items of each section. Matched by the section's name (ids differ per database);
        //    a section that already has items is left alone.
        var sections = await db.SectionTypes.ToListAsync();
        var seeded = await db.SectionItemTypes.Select(i => i.SectionTypeId).Distinct().ToListAsync();
        foreach (var section in sections.Where(s => !seeded.Contains(s.Id)))
        {
            if (!Checklist.TryGetValue(section.NameAr, out var names)) continue;
            db.SectionItemTypes.AddRange(names.Select((name, i) => new SectionItemType
            {
                Id = Guid.NewGuid(), SectionTypeId = section.Id, NameAr = name, SortOrder = i + 1
            }));
        }
        await db.SaveChangesAsync();

        // 3. First admin account (only if no admin exists yet)
        var email = config["Seed:AdminEmail"];
        var password = config["Seed:AdminPassword"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            return;   // no secrets configured: skip quietly

        if (!await db.Users.AnyAsync(u => u.Role == UserRole.Admin))
        {
            var admin = new User
            {
                Id = Guid.NewGuid(),
                Role = UserRole.Admin,
                Email = email.Trim().ToLowerInvariant(),
                FullName = "الأدمن",
                Status = UserStatus.Active,
                EmailVerifiedAt = DateTime.UtcNow
            };
            admin.PasswordHash = new PasswordHasher<User>().HashPassword(admin, password);
            db.Users.Add(admin);
            await db.SaveChangesAsync();
        }
    }
}