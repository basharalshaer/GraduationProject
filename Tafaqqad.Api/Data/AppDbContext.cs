using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<LoginThrottle> LoginThrottles => Set<LoginThrottle>();
    public DbSet<AuthToken> AuthTokens => Set<AuthToken>();
    public DbSet<OfficeAccountRequest> OfficeAccountRequests => Set<OfficeAccountRequest>();
    public DbSet<RequestDocument> RequestDocuments => Set<RequestDocument>();
    public DbSet<Office> Offices => Set<Office>();
    public DbSet<OfficeWorkingHour> OfficeWorkingHours => Set<OfficeWorkingHour>();
    public DbSet<OfficePrice> OfficePrices => Set<OfficePrice>();
    public DbSet<Engineer> Engineers => Set<Engineer>();
    public DbSet<Property> Properties => Set<Property>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<BookingStatusHistory> BookingStatusHistories => Set<BookingStatusHistory>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<SectionType> SectionTypes => Set<SectionType>();
    public DbSet<InspectionReport> InspectionReports => Set<InspectionReport>();
    public DbSet<ReportSection> ReportSections => Set<ReportSection>();
    public DbSet<ReportPhoto> ReportPhotos => Set<ReportPhoto>();
    public DbSet<SectionItemType> SectionItemTypes => Set<SectionItemType>();
    public DbSet<ReportItem> ReportItems => Set<ReportItem>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<Favorite> Favorites => Set<Favorite>();
    public DbSet<AdRequest> AdRequests => Set<AdRequest>();
    public DbSet<MaintenanceAd> MaintenanceAds => Set<MaintenanceAd>();
    public DbSet<MaintenanceAdSection> MaintenanceAdSections => Set<MaintenanceAdSection>();
    public DbSet<AdClick> AdClicks => Set<AdClick>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void ConfigureConventions(ModelConfigurationBuilder cb)
    {
        // Enums are stored as readable text in SQL Server
        cb.Properties<UserRole>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<UserStatus>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<TokenType>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<RequestStatus>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<DocumentType>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<OfficeStatus>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<EngineerStatus>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<PropertyType>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<BookingStatus>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<PaymentStatus>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<ReportStatus>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<AiExplanationStatus>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<SectionRating>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<ItemRating>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<RejectionReasonCode>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<AdRequestStatus>().HaveConversion<string>().HaveMaxLength(30);
        cb.Properties<BookingTimeSlot>().HaveConversion<string>().HaveMaxLength(30);

        cb.Properties<decimal>().HavePrecision(18, 2);   // money and areas
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        // Default: no cascade deletes anywhere (specific exceptions are below)
        foreach (var fk in b.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.Restrict;

        // ---- Users and tokens ----
        b.Entity<User>(e =>
        {
            e.Property(x => x.Email).HasMaxLength(256);
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.FullName).HasMaxLength(150);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.Property(x => x.Nickname).HasMaxLength(50);
            e.Property(x => x.Bio).HasMaxLength(500);
            e.Property(x => x.AvatarUrl).HasMaxLength(300);
        });

        // Task 7: failed logins per email
        b.Entity<LoginThrottle>(e =>
        {
            e.HasKey(x => x.EmailHash);
            e.Property(x => x.EmailHash).HasMaxLength(64);
            e.HasIndex(x => x.LastFailedAt);
        });

        // ---- Favourite offices (one row per client + office) ----
        b.Entity<Favorite>(e =>
        {
            e.HasKey(x => new { x.UserId, x.OfficeId });
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasOne(x => x.Office).WithMany().HasForeignKey(x => x.OfficeId);
        });

        b.Entity<AuthToken>(e =>
        {
            e.Property(x => x.TokenHash).HasMaxLength(128);
            e.HasIndex(x => x.TokenHash);
            e.HasOne(x => x.User).WithMany(u => u.AuthTokens).HasForeignKey(x => x.UserId);
        });

        // ---- Office account requests ----
        b.Entity<OfficeAccountRequest>(e =>
        {
            e.Property(x => x.ReferenceNo).HasMaxLength(30);
            e.HasIndex(x => x.ReferenceNo).IsUnique();
            e.Property(x => x.OfficeName).HasMaxLength(200);
            e.Property(x => x.CommercialRegNo).HasMaxLength(50);
            e.Property(x => x.LicenseNo).HasMaxLength(50);
            e.HasIndex(x => x.LicenseNo);
            e.Property(x => x.City).HasMaxLength(80);
            e.Property(x => x.ContactName).HasMaxLength(150);
            e.Property(x => x.Email).HasMaxLength(256);
            e.HasIndex(x => x.Email);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.HasOne(x => x.ReviewedByUser).WithMany().HasForeignKey(x => x.ReviewedByUserId);
            e.HasOne(x => x.PreviousRequest).WithMany().HasForeignKey(x => x.PreviousRequestId);
        });

        b.Entity<RequestDocument>(e =>
        {
            e.Property(x => x.FileUrl).HasMaxLength(500);
            e.HasOne(x => x.Request).WithMany(r => r.Documents).HasForeignKey(x => x.RequestId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ---- Ad requests (maintenance companies applying to advertise) ----
        b.Entity<AdRequest>(e =>
        {
            e.Property(x => x.ReferenceNo).HasMaxLength(30);
            e.HasIndex(x => x.ReferenceNo).IsUnique();
            e.Property(x => x.CompanyName).HasMaxLength(200);
            e.Property(x => x.ContactName).HasMaxLength(150);
            e.Property(x => x.Email).HasMaxLength(256);
            e.HasIndex(x => x.Email);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.Property(x => x.WebsiteUrl).HasMaxLength(500);
            e.Property(x => x.Description).HasMaxLength(300);
            e.Property(x => x.ImagePath).HasMaxLength(500);
            e.Property(x => x.AdminNotes).HasMaxLength(1000);
            e.HasIndex(x => x.Status);
            e.HasOne(x => x.ReviewedByUser).WithMany().HasForeignKey(x => x.ReviewedByUserId);
        });

        // ---- Maintenance ads (approved ad requests) ----
        b.Entity<MaintenanceAd>(e =>
        {
            e.Property(x => x.CompanyName).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(300);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.Property(x => x.WebsiteUrl).HasMaxLength(500);
            e.Property(x => x.ImagePath).HasMaxLength(500);
            e.HasIndex(x => x.AdRequestId).IsUnique();   // one ad per request: two admins cannot approve the same request twice
            e.HasIndex(x => x.EndsAt);
            e.HasOne(x => x.AdRequest).WithMany().HasForeignKey(x => x.AdRequestId);
        });

        b.Entity<MaintenanceAdSection>(e =>
        {
            e.HasKey(x => new { x.AdId, x.SectionTypeId });
            e.HasOne(x => x.Ad).WithMany(a => a.Sections).HasForeignKey(x => x.AdId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.SectionType).WithMany().HasForeignKey(x => x.SectionTypeId);
        });

        b.Entity<AdClick>(e =>
        {
            e.HasOne(x => x.Ad).WithMany(a => a.Clicks).HasForeignKey(x => x.AdId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.AdId, x.CreatedAt });   // clicks of one ad over time
        });

        // ---- Offices ----
        b.Entity<Office>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.LicenseNo).HasMaxLength(50);
            e.HasIndex(x => x.LicenseNo).IsUnique();
            e.Property(x => x.City).HasMaxLength(80);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.Property(x => x.LogoUrl).HasMaxLength(500);
            e.Property(x => x.SealUrl).HasMaxLength(500);
            e.Property(x => x.RatingAvg).HasPrecision(3, 2);
            e.HasOne(x => x.OwnerUser).WithOne().HasForeignKey<Office>(x => x.OwnerUserId);
            e.HasIndex(x => x.OwnerUserId).IsUnique();
        });

        b.Entity<OfficeWorkingHour>(e =>
        {
            e.HasIndex(x => new { x.OfficeId, x.Weekday }).IsUnique();
            e.HasOne(x => x.Office).WithMany(o => o.WorkingHours).HasForeignKey(x => x.OfficeId);
        });

        b.Entity<OfficePrice>(e =>
        {
            e.Property(x => x.PricePerM2).HasPrecision(18, 2);
            e.HasIndex(x => new { x.OfficeId, x.PropertyType }).IsUnique();   // one price per type
            e.HasOne(x => x.Office).WithMany(o => o.Prices).HasForeignKey(x => x.OfficeId);
        });

        b.Entity<Engineer>(e =>
        {
            e.Property(x => x.Specialty).HasMaxLength(80);
            e.Property(x => x.SyndicateNo).HasMaxLength(50);
            e.Property(x => x.MaxDailyInspections).HasDefaultValue(3);   // Task 4: existing engineers get 3
            e.HasOne(x => x.User).WithOne().HasForeignKey<Engineer>(x => x.UserId);
            e.HasIndex(x => x.UserId).IsUnique();
            e.HasOne(x => x.Office).WithMany(o => o.Engineers).HasForeignKey(x => x.OfficeId);
        });

        // ---- Properties and bookings ----
        b.Entity<Property>(e =>
        {
            e.Property(x => x.Address).HasMaxLength(300);
            e.Property(x => x.Lat).HasPrecision(9, 6);
            e.Property(x => x.Lng).HasPrecision(9, 6);
            e.Property(x => x.LocationUrl).HasMaxLength(500);
            e.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId);
        });

        b.Entity<Booking>(e =>
        {
            e.Property(x => x.PriceReason).HasMaxLength(500);
            e.Property(x => x.RejectionReason).HasMaxLength(500);
            e.HasIndex(x => new { x.OfficeId, x.ScheduledDate });
            e.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId);
            e.HasOne(x => x.Office).WithMany().HasForeignKey(x => x.OfficeId);
            e.HasOne(x => x.Property).WithMany(p => p.Bookings).HasForeignKey(x => x.PropertyId);
            e.HasOne(x => x.Engineer).WithMany().HasForeignKey(x => x.EngineerId);
        });

        b.Entity<BookingStatusHistory>(e =>
        {
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasOne(x => x.Booking).WithMany(x => x.StatusHistory).HasForeignKey(x => x.BookingId);
            e.HasOne(x => x.ChangedByUser).WithMany().HasForeignKey(x => x.ChangedByUserId);
        });

        b.Entity<Payment>(e =>
        {
            e.HasOne(x => x.Booking).WithOne(x => x.Payment).HasForeignKey<Payment>(x => x.BookingId);
            e.HasIndex(x => x.BookingId).IsUnique();
        });

        // ---- Reports ----
        b.Entity<SectionType>(e =>
        {
            e.Property(x => x.NameAr).HasMaxLength(100);
            e.Property(x => x.Weight).HasPrecision(5, 2);
            e.HasIndex(x => x.NameAr).IsUnique();
        });

        b.Entity<InspectionReport>(e =>
        {
            e.Property(x => x.ReportNo).HasMaxLength(30);
            e.HasIndex(x => x.ReportNo).IsUnique();
            e.Property(x => x.PdfUrl).HasMaxLength(500);
            e.Property(x => x.SealUrl).HasMaxLength(500);
            e.Property(x => x.VerifyToken).HasMaxLength(32);
            e.HasIndex(x => x.VerifyToken).IsUnique();   // V1: many reports may have none (SQL Server skips the empty ones)
            e.Property(x => x.AiModel).HasMaxLength(100);
            e.HasOne(x => x.Booking).WithOne(x => x.Report).HasForeignKey<InspectionReport>(x => x.BookingId);
            e.HasIndex(x => x.BookingId).IsUnique();
            e.HasOne(x => x.Engineer).WithMany().HasForeignKey(x => x.EngineerId);
        });

        b.Entity<ReportSection>(e =>
        {
            e.HasIndex(x => new { x.ReportId, x.SectionTypeId }).IsUnique();
            e.HasOne(x => x.Report).WithMany(r => r.Sections).HasForeignKey(x => x.ReportId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.SectionType).WithMany().HasForeignKey(x => x.SectionTypeId);
        });

        b.Entity<ReportPhoto>(e =>
        {
            e.Property(x => x.FileUrl).HasMaxLength(500);
            e.Property(x => x.Caption).HasMaxLength(200);
            e.HasOne(x => x.ReportSection).WithMany(s => s.Photos).HasForeignKey(x => x.ReportSectionId)
             .OnDelete(DeleteBehavior.Cascade);
            // NoAction: photos already cascade from the section (SQL Server refuses a second cascade path)
            e.HasOne(x => x.ReportItem).WithMany().HasForeignKey(x => x.ReportItemId)
             .OnDelete(DeleteBehavior.NoAction);
        });

        b.Entity<SectionItemType>(e =>
        {
            e.Property(x => x.NameAr).HasMaxLength(150);
            e.HasIndex(x => new { x.SectionTypeId, x.NameAr }).IsUnique();
            e.HasOne(x => x.SectionType).WithMany().HasForeignKey(x => x.SectionTypeId);
        });

        b.Entity<ReportItem>(e =>
        {
            e.Property(x => x.CustomName).HasMaxLength(150);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.HasIndex(x => new { x.ReportSectionId, x.ItemTypeId }).IsUnique();   // a checklist item once per section
            e.HasOne(x => x.ReportSection).WithMany().HasForeignKey(x => x.ReportSectionId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.ItemType).WithMany().HasForeignKey(x => x.ItemTypeId);
        });

        // ---- Reviews and audit ----
        b.Entity<Review>(e =>
        {
            e.ToTable(t => t.HasCheckConstraint("CK_Review_Rating", "[Rating] BETWEEN 1 AND 5"));
            e.Property(x => x.Comment).HasMaxLength(1000);       // C2
            e.Property(x => x.ReviewerName).HasMaxLength(150);   // C2
            e.HasOne(x => x.Booking).WithOne(x => x.Review).HasForeignKey<Review>(x => x.BookingId);
            e.HasIndex(x => x.BookingId).IsUnique();
            e.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId);
            e.HasOne(x => x.Office).WithMany().HasForeignKey(x => x.OfficeId);
        });

        b.Entity<AuditLog>(e =>
        {
            e.Property(x => x.Action).HasMaxLength(100);
            e.HasOne(x => x.ActorUser).WithMany().HasForeignKey(x => x.ActorUserId);
            e.HasOne(x => x.Office).WithMany().HasForeignKey(x => x.OfficeId);
        });
    }
}