using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// Starts the real API in memory on top of a separate test database.
public class TafaqqadFactory : WebApplicationFactory<Program>
{
    public const string AdminEmail = "admin@tests.local";
    public const string AdminPassword = "Admin@12345";   // test only

    /// AD2: a test client can send this header to choose the IP address the app sees for it
    public const string TestIpHeader = "X-Test-Ip";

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
        Set("BookingExpiry__Enabled", "false");   // task 2: the tests run the expiry themselves, never in the background

        Set("Commission__Percent", "10");         // CM1

        // A fresh, migrated database. The app seeds the admin itself when it starts.
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).Options;
        using var db = new AppDbContext(options);
        db.Database.EnsureDeleted();
        db.Database.Migrate();
    }

    /// Every email the app "sent" during the tests.
    public FakeEmailSender Emails => Services.GetRequiredService<FakeEmailSender>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");   // not Development: no local appsettings.Development.json, no Swagger

        builder.ConfigureTestServices(services =>
        {
            // C4b: keep emails in memory instead of printing them
            services.RemoveAll<IAppEmailSender>();
            services.AddSingleton<FakeEmailSender>();
            services.AddSingleton<IAppEmailSender>(sp => sp.GetRequiredService<FakeEmailSender>());

            // AD2: every test client has no IP, so without this the "public-form" limit (5 an hour per IP) would be
            // counted for the whole suite. With the header above, each test can count its own.
            services.AddTransient<Microsoft.AspNetCore.Hosting.IStartupFilter, TestIpStartupFilter>();

            // E1: no real AI in the tests. Off by default; a test turns it on with FakeExplainer.Enabled.
            services.RemoveAll<IReportExplainer>();
            services.AddSingleton<FakeExplainer>();
            services.AddSingleton<IReportExplainer>(sp => sp.GetRequiredService<FakeExplainer>());

            // Every test client has no IP address, so the whole suite shares one "unknown" partition of the
            // global limit (300 requests per minute). A big suite goes over it and fails with 429 at random.
            // Only the global backstop is turned off; the per-endpoint policies (login, public-form...) stay on.
            services.PostConfigure<RateLimiterOptions>(options => options.GlobalLimiter = null);
        });
    }

    /// Runs before the rate limiter and sets the client IP from the test header
    private sealed class TestIpStartupFilter : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(
            Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) =>
            app =>
            {
                // The plain IApplicationBuilder.Use: no extra using is needed
                app.Use(nextMiddleware => async context =>
                {
                    if (context.Request.Headers.TryGetValue(TestIpHeader, out var value)
                        && System.Net.IPAddress.TryParse(value.ToString(), out var address))
                    {
                        context.Connection.RemoteIpAddress = address;
                    }

                    await nextMiddleware(context);
                });
                next(app);
            };
    }

    private static void Set(string name, string value) =>
        Environment.SetEnvironmentVariable(name, value);
}