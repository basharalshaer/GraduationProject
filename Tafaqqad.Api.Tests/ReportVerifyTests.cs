using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// V1 to V3: the random code of an issued report, the public page that checks it, and its QR on the PDF.
[Collection(ApiCollection.Name)]
public class ReportVerifyTests
{
    private const string EngineerName = "Eng Verify";

    private readonly TafaqqadFactory _factory;
    public ReportVerifyTests(TafaqqadFactory factory) => _factory = factory;

    private record Draft(User Client, Office Office, HttpClient Engineer, Guid BookingId);

    /// An in-progress booking with a complete draft report, ready to be issued.
    private async Task<Draft> CompleteDraftAsync()
    {
        var client = await _factory.AddClientAsync("Secret Client Name");
        var office = await _factory.AddOfficeAsync();
        var engineerUser = await _factory.AddUserAsync(UserRole.Engineer, EngineerName);
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.InProgress);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var engineer = new Engineer
            {
                Id = Guid.NewGuid(),
                UserId = engineerUser.Id,
                OfficeId = office.Id,
                Specialty = "Civil",
                SyndicateNo = "SYN-" + Guid.NewGuid().ToString("N")[..8]
            };
            db.Engineers.Add(engineer);
            await db.SaveChangesAsync();
            await db.Bookings.Where(b => b.Id == booking.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.EngineerId, engineer.Id));
        }

        var http = _factory.CreateClientFor(engineerUser);
        var url = $"/api/engineer/inspections/{booking.Id}/report";
        (await http.PostAsync(url, null)).EnsureSuccessStatusCode();

        var report = await http.GetFromJsonAsync<JsonElement>(url);
        var sections = report.GetProperty("sections").EnumerateArray()
            .Select(s => new { sectionTypeId = s.GetProperty("sectionTypeId").GetGuid(), rating = "Ok", notes = "" })
            .ToList();
        (await http.PutAsJsonAsync(url, new { summary = "Secret summary", sections })).EnsureSuccessStatusCode();

        return new Draft(client, office, http, booking.Id);
    }

    private async Task<InspectionReport> IssueAsync(Draft draft)
    {
        (await draft.Engineer.PostAsync($"/api/engineer/inspections/{draft.BookingId}/report/issue", null))
            .EnsureSuccessStatusCode();
        return await ReportOfAsync(draft.BookingId);
    }

    private Task<InspectionReport> ReportOfAsync(Guid bookingId) =>
        _factory.QueryAsync(db => db.InspectionReports.AsNoTracking().SingleAsync(r => r.BookingId == bookingId));

    private async Task AssertNotFoundAsync(string token)
    {
        var response = await _factory.CreateClient().GetAsync($"/api/reports/verify/{token}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("REPORT_NOT_FOUND", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_report_gets_its_own_random_code_only_when_it_is_issued()
    {
        var first = await CompleteDraftAsync();
        var second = await CompleteDraftAsync();
        Assert.Null((await ReportOfAsync(first.BookingId)).VerifyToken);
        Assert.Null((await ReportOfAsync(second.BookingId)).VerifyToken);   // two empty codes don't break the unique index

        var firstToken = (await IssueAsync(first)).VerifyToken;
        var secondToken = (await IssueAsync(second)).VerifyToken;

        Assert.Matches("^[0-9a-f]{32}$", firstToken);
        Assert.Matches("^[0-9a-f]{32}$", secondToken);
        Assert.NotEqual(firstToken, secondToken);
    }

    [Fact]
    public async Task Anyone_with_the_code_sees_the_report_facts_and_nothing_private()
    {
        var draft = await CompleteDraftAsync();
        var report = await IssueAsync(draft);

        var response = await _factory.CreateClient().GetAsync($"/api/reports/verify/{report.VerifyToken}");   // no login
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(report.ReportNo, body.GetProperty("reportNo").GetString());
        Assert.Equal(draft.Office.Name, body.GetProperty("officeName").GetString());
        Assert.Equal("Amman", body.GetProperty("officeCity").GetString());
        Assert.Equal(EngineerName, body.GetProperty("engineerName").GetString());
        Assert.Equal(100, body.GetProperty("overallScore").GetInt32());
        Assert.Equal("Apartment", body.GetProperty("propertyType").GetString());
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("issuedAt").ValueKind);

        // The exact list of fields: adding a private one later (client, address, ids...) fails here
        var fields = body.EnumerateObject().Select(p => p.Name).Order().ToArray();
        Assert.Equal(
            new[] { "engineerName", "issuedAt", "officeCity", "officeName", "overallScore", "propertyType", "reportNo" },
            fields);
    }

    [Theory]
    [InlineData("00000000000000000000000000000000")]     // the right shape, but nobody's code
    [InlineData("RPT-2026-0001")]                        // the report number is not the code
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]     // the right length, wrong letters
    [InlineData("000000000000000000000000000000000000")] // too long
    public async Task A_wrong_code_is_not_found(string token) => await AssertNotFoundAsync(token);

    [Fact]
    public async Task A_report_that_is_not_issued_is_not_found_even_with_a_code()
    {
        var draft = await CompleteDraftAsync();
        var token = Guid.NewGuid().ToString("N");
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.InspectionReports.Where(r => r.BookingId == draft.BookingId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.VerifyToken, token));
        }

        await AssertNotFoundAsync(token);
    }

    [Fact]
    public async Task The_pdf_of_an_issued_report_is_made_and_the_report_carries_the_syndicate_number()
    {
        var draft = await CompleteDraftAsync();
        var report = await IssueAsync(draft);
        var clientHttp = _factory.CreateClientFor(draft.Client);

        var pdf = await clientHttp.GetAsync($"/api/reports/{report.Id}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);

        var view = await clientHttp.GetFromJsonAsync<JsonElement>($"/api/client/bookings/{draft.BookingId}/report");
        Assert.StartsWith("SYN-", view.GetProperty("engineerSyndicateNo").GetString());
    }

    [Fact]
    public async Task The_pdf_draws_the_qr_only_when_there_is_a_link()
    {
        var report = await IssueAsync(await CompleteDraftAsync());
        var view = await _factory.QueryAsync(db => ReportViewQuery.FindAsync(db, r => r.Id == report.Id));
        Assert.NotNull(view);

        var noPhotos = new Dictionary<Guid, string>();
        var without = ReportPdfBuilder.Build(view, noPhotos);
        var with = ReportPdfBuilder.Build(view, noPhotos, verifyUrl: $"http://localhost:5173/verify/{report.VerifyToken}");

        Assert.True(with.Length > without.Length, "The PDF with a link should also hold the QR image.");
    }
}