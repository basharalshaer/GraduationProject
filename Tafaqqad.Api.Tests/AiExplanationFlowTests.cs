using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// Replaces Gemini in the tests: answers at once with a fixed explanation, or fails on request.
public sealed class FakeExplainer : IReportExplainer
{
    public volatile bool Enabled;
    public volatile bool FailForGood;

    public bool IsEnabled => Enabled;
    public string ModelName => "fake-model";

    public Task<AiExplanationDto> ExplainAsync(ReportViewDto report, CancellationToken ct = default)
    {
        if (FailForGood) throw new ExplainerException("The fake AI failed.", transient: false);

        var sections = report.Sections.OrderBy(s => s.SortOrder).ToList();
        return Task.FromResult(new AiExplanationDto
        {
            Overview = "نظرة عامة تجريبية",
            Sections = sections.Select(s => new AiSectionExplanationDto
            {
                SectionTypeId = s.SectionTypeId,
                Explanation = $"شرح {s.NameAr}",
                Meaning = "معنى تجريبي",
                Action = "إجراء تجريبي",
                Urgency = s.Rating == "Ok" ? "None" : "Soon"
            }).ToList(),
            Priorities = sections.Where(s => s.Rating != "Ok").Select(s => new AiPriorityDto
            {
                SectionTypeId = s.SectionTypeId, Reason = "سبب تجريبي", Urgency = "Soon"
            }).ToList()
        });
    }
}

/// E1: issuing a report starts the explanation in the background; the PDF is rebuilt and the client emailed after.
[Collection(ApiCollection.Name)]
public class AiExplanationFlowTests
{
    private readonly TafaqqadFactory _factory;
    private readonly FakeExplainer _ai;

    public AiExplanationFlowTests(TafaqqadFactory factory)
    {
        _factory = factory;
        _ai = factory.Services.GetRequiredService<FakeExplainer>();
    }

    private record Setup(User Client, HttpClient Engineer, HttpClient ClientHttp, Guid BookingId);

    /// A client, an office, an engineer and an in-progress booking with a complete draft report (all through the API).
    private async Task<Setup> ReadyToIssueAsync()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var engineerUser = await _factory.AddUserAsync(UserRole.Engineer, "Eng Test");
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.InProgress);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Data.AppDbContext>();
            var engineer = new Engineer
            {
                Id = Guid.NewGuid(), UserId = engineerUser.Id, OfficeId = office.Id,
                Specialty = "Civil", SyndicateNo = "SYN-" + Guid.NewGuid().ToString("N")[..8]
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
            .Select(s => new { sectionTypeId = s.GetProperty("sectionTypeId").GetGuid(), rating = "Ok", notes = "" }).ToList();
        var put = await http.PutAsJsonAsync(url, new { summary = "ملخص تجريبي", sections });
        put.EnsureSuccessStatusCode();

        return new Setup(client, http, _factory.CreateClientFor(client), booking.Id);
    }

    private async Task<InspectionReport> WaitForAiAsync(Guid bookingId, AiExplanationStatus expected)
    {
        for (var i = 0; i < 100; i++)
        {
            var r = await _factory.QueryAsync(db => db.InspectionReports.AsNoTracking().SingleAsync(x => x.BookingId == bookingId));
            if (r.AiStatus == expected) return r;
            await Task.Delay(100);
        }
        throw new Xunit.Sdk.XunitException($"The AI status never became {expected}.");
    }

    private static async Task<InspectionReport> ReportOf(TafaqqadFactory f, Guid bookingId) =>
        await f.QueryAsync(db => db.InspectionReports.AsNoTracking().SingleAsync(x => x.BookingId == bookingId));

    [Fact]
    public async Task Issuing_with_the_AI_on_explains_in_the_background_then_builds_the_pdf_and_emails_the_client()
    {
        _ai.Enabled = true;
        try
        {
            var s = await ReadyToIssueAsync();

            var issue = await s.Engineer.PostAsync($"/api/engineer/inspections/{s.BookingId}/report/issue", null);
            Assert.Equal(HttpStatusCode.OK, issue.StatusCode);

            var report = await WaitForAiAsync(s.BookingId, AiExplanationStatus.Ready);
            Assert.Equal("fake-model", report.AiModel);
            Assert.NotNull(report.AiExplanationJson);

            // The client's report now carries the explanation
            var view = await s.ClientHttp.GetFromJsonAsync<JsonElement>($"/api/client/bookings/{s.BookingId}/report");
            Assert.Equal("Ready", view.GetProperty("aiStatus").GetString());
            Assert.Equal(5, view.GetProperty("aiExplanation").GetProperty("sections").GetArrayLength());

            // The PDF is made with the explanation and the client is emailed once, after that
            var pdf = await s.ClientHttp.GetAsync($"/api/reports/{report.Id}/pdf");
            Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync())[..4]));

            var emails = await WaitForEmailsAsync(s.Client.Email, 1);
            Assert.Single(emails);
            Assert.Contains("الذكاء الاصطناعي", emails[0].Body);
        }
        finally { _ai.Enabled = false; }
    }

    [Fact]
    public async Task When_the_AI_fails_the_report_stays_issued_the_client_is_still_emailed_and_a_retry_works_without_a_second_email()
    {
        _ai.Enabled = true;
        _ai.FailForGood = true;
        try
        {
            var s = await ReadyToIssueAsync();
            (await s.Engineer.PostAsync($"/api/engineer/inspections/{s.BookingId}/report/issue", null)).EnsureSuccessStatusCode();

            var failed = await WaitForAiAsync(s.BookingId, AiExplanationStatus.Failed);
            Assert.Equal(ReportStatus.Issued, failed.Status);

            var emails = await WaitForEmailsAsync(s.Client.Email, 1);
            Assert.Single(emails);
            Assert.DoesNotContain("الذكاء الاصطناعي", emails[0].Body);

            // The client still reads the report, just without an explanation
            var view = await s.ClientHttp.GetFromJsonAsync<JsonElement>($"/api/client/bookings/{s.BookingId}/report");
            Assert.Equal("Failed", view.GetProperty("aiStatus").GetString());
            Assert.Equal(JsonValueKind.Null, view.GetProperty("aiExplanation").ValueKind);

            // Retry: allowed after a failure, and it does not email the client again
            _ai.FailForGood = false;
            var retry = await s.Engineer.PostAsync($"/api/engineer/inspections/{s.BookingId}/report/ai-explanation", null);
            Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
            await WaitForAiAsync(s.BookingId, AiExplanationStatus.Ready);
            Assert.Single(_factory.Emails.SentTo(s.Client.Email));

            // Done: asking again is refused
            var again = await s.Engineer.PostAsync($"/api/engineer/inspections/{s.BookingId}/report/ai-explanation", null);
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }
        finally { _ai.Enabled = false; _ai.FailForGood = false; }
    }

    [Fact]
    public async Task With_the_AI_off_issuing_works_as_before_and_the_client_is_emailed_at_once()
    {
        _ai.Enabled = false;
        var s = await ReadyToIssueAsync();

        (await s.Engineer.PostAsync($"/api/engineer/inspections/{s.BookingId}/report/issue", null)).EnsureSuccessStatusCode();

        var report = await ReportOf(_factory, s.BookingId);
        Assert.Equal(AiExplanationStatus.None, report.AiStatus);
        Assert.Single(_factory.Emails.SentTo(s.Client.Email));

        var retry = await s.Engineer.PostAsync($"/api/engineer/inspections/{s.BookingId}/report/ai-explanation", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, retry.StatusCode);
    }

    [Fact]
    public async Task A_cached_pdf_made_before_the_explanation_is_rebuilt_with_it()
    {
        _ai.Enabled = false;
        var s = await ReadyToIssueAsync();
        (await s.Engineer.PostAsync($"/api/engineer/inspections/{s.BookingId}/report/issue", null)).EnsureSuccessStatusCode();
        var report = await ReportOf(_factory, s.BookingId);

        var before = await (await s.ClientHttp.GetAsync($"/api/reports/{report.Id}/pdf")).Content.ReadAsByteArrayAsync();
        var again = await (await s.ClientHttp.GetAsync($"/api/reports/{report.Id}/pdf")).Content.ReadAsByteArrayAsync();
        Assert.Equal(before.Length, again.Length);   // no explanation yet: the cached file is served

        // The explanation arrives later (as if made by the background job)
        var explanation = await _ai.ExplainAsync(new ReportViewDto { Sections = (await _factory.QueryAsync(db => db.ReportSections.AsNoTracking()
            .Where(x => x.ReportId == report.Id).Select(x => new { x.SectionTypeId, x.SectionType.NameAr, x.SectionType.SortOrder }).ToListAsync()))
            .Select(x => new ReportSectionDto { SectionTypeId = x.SectionTypeId, NameAr = x.NameAr, SortOrder = x.SortOrder, Rating = "Ok" }).ToList() });
        var json = JsonSerializer.Serialize(explanation);
        await _factory.QueryAsync(async db =>
        {
            await db.InspectionReports.Where(x => x.Id == report.Id).ExecuteUpdateAsync(u => u
                .SetProperty(x => x.AiStatus, AiExplanationStatus.Ready)
                .SetProperty(x => x.AiExplanationJson, json)
                .SetProperty(x => x.AiGeneratedAt, DateTime.UtcNow.AddSeconds(2)));
            return 0;
        });

        var after = await (await s.ClientHttp.GetAsync($"/api/reports/{report.Id}/pdf")).Content.ReadAsByteArrayAsync();
        Assert.True(after.Length > before.Length, $"The PDF was not rebuilt ({before.Length} -> {after.Length} bytes).");
    }

    [Fact]
    public async Task A_draft_report_cannot_ask_for_an_explanation()
    {
        _ai.Enabled = true;
        try
        {
            var s = await ReadyToIssueAsync();

            var response = await s.Engineer.PostAsync($"/api/engineer/inspections/{s.BookingId}/report/ai-explanation", null);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("REPORT_NOT_ISSUED", json.RootElement.GetProperty("code").GetString());
        }
        finally { _ai.Enabled = false; }
    }

    [Fact]
    public async Task Another_engineer_cannot_ask_for_an_explanation()
    {
        _ai.Enabled = true;
        try
        {
            var s = await ReadyToIssueAsync();
            (await s.Engineer.PostAsync($"/api/engineer/inspections/{s.BookingId}/report/issue", null)).EnsureSuccessStatusCode();
            await WaitForAiAsync(s.BookingId, AiExplanationStatus.Ready);

            var other = await ReadyToIssueAsync();   // a different engineer
            var response = await other.Engineer.PostAsync($"/api/engineer/inspections/{s.BookingId}/report/ai-explanation", null);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally { _ai.Enabled = false; }
    }

    private async Task<IReadOnlyList<SentEmail>> WaitForEmailsAsync(string to, int count)
    {
        for (var i = 0; i < 100; i++)
        {
            var sent = _factory.Emails.SentTo(to);
            if (sent.Count >= count) return sent;
            await Task.Delay(100);
        }
        throw new Xunit.Sdk.XunitException($"No email arrived for {to}.");
    }
}
