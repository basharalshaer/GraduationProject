using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;

namespace Tafaqqad.Api.Tests;

/// Starts the real API in memory on top of a separate test database.
public class TafaqqadFactory : WebApplicationFactory<Program>
{
    public const string AdminEmail = "admin@tests.local";
    public const string AdminPassword = "Admin@12345";   // test only

    // Set TAFAQQAD_TEST_CONNECTION to use another SQL Server. The database name must end with _Tests.
    private static readonly string ConnectionString =
        Environment.GetEnvironmentVariable("TAFAQQAD_TEST_CONNECTION")
        ?? "Server=localhost;Database=TafaqqadDb_Tests;Trusted_Connection=True;TrustServerCertificate=True";

    public TafaqqadFactory()
    {
        // The database is dropped and rebuilt on every run, so it must never be a real one
        var database = new SqlConnectionStringBuilder(ConnectionString).InitialCatalog;
        if (!database.EndsWith("_Tests", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Refusing to reset database '{database}': a test database name must end with _Tests.");

        // Environment variables win over appsettings*.json, so the tests never depend on local secrets.
        // They are read when the host starts, so they must be set before the first request.
        Set("ConnectionStrings__Default", ConnectionString);
        Set("Jwt__Key", "test-only-key-0123456789-0123456789-abcdef");
        Set("Jwt__Issuer", "tafaqqad-tests");
        Set("Jwt__Audience", "tafaqqad-tests");
        Set("App__FrontendBaseUrl", "http://localhost:5173");
        Set("Cors__Origins__0", "http://localhost:5173");
        Set("Seed__AdminEmail", AdminEmail);
        Set("Seed__AdminPassword", AdminPassword);

        // A fresh, migrated database. The app seeds the admin itself when it starts.
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).Options;
        using var db = new AppDbContext(options);
        db.Database.EnsureDeleted();
        db.Database.Migrate();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");   // not Development: no local appsettings.Development.json, no Swagger
    }

    private static void Set(string name, string value) =>
        Environment.SetEnvironmentVariable(name, value);
}