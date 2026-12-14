using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// E1: the Gemini explainer, tested without the network (a fake HTTP handler answers).
public class AiExplanationTests
{
    private static readonly Guid S1 = Guid.NewGuid();
    private static readonly Guid S2 = Guid.NewGuid();

    private class FakeHandler : HttpMessageHandler
    {
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Body = "{}";
        public string? LastRequestBody;
        public string? LastKeyHeader;
        public Uri? LastUri;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastUri = request.RequestUri;
            LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            LastKeyHeader = request.Headers.TryGetValues("x-goog-api-key", out var v) ? v.FirstOrDefault() : null;
            return new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
        }
    }

    private static GeminiReportExplainer Make(FakeHandler handler, string? key = "test-key") =>
        new(new HttpClient(handler), Options.Create(new GeminiOptions { ApiKey = key, Model = "gemini-test" }),
            NullLogger<GeminiReportExplainer>.Instance);

    private static ReportViewDto Report() => new()
    {
        Id = Guid.NewGuid(),
        ReportNo = "RPT-2026-0001",
        Status = "Issued",
        OverallScore = 70,
        Summary = "ملخص المهندس",
        InspectionDate = new DateOnly(2026, 12, 1),
        Property = new BookingPropertyDto { Type = "Apartment", AreaM2 = 120, Address = "SECRET-ADDRESS-123", Lat = 31.9m, Lng = 35.9m },
        Sections =
        {
            new ReportSectionDto { SectionTypeId = S1, NameAr = "الكهرباء", SortOrder = 2, Rating = "Bad", Notes = "ملاحظة كهرباء" },
            new ReportSectionDto { SectionTypeId = S2, NameAr = "الحالة الإنشائية", SortOrder = 1, Rating = "Ok" }
        }
    };

    private static string GeminiAnswer(string innerJson, string finish = "STOP") =>
        JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new { finishReason = finish, content = new { parts = new object[] { new { thought = true, text = "thinking" }, new { text = innerJson } } } }
            },
            usageMetadata = new { promptTokenCount = 10, candidatesTokenCount = 20, thoughtsTokenCount = 5 }
        });

    private const string GoodInner = """
        {"overview":"نظرة عامة","sections":[
          {"sectionIndex":1,"explanation":"e1","meaning":"m1","action":"a1","urgency":"None"},
          {"sectionIndex":2,"explanation":"e2","meaning":"m2","action":"a2","urgency":"immediate"},
          {"sectionIndex":2,"explanation":"dup","meaning":"dup","action":"dup","urgency":"Soon"},
          {"sectionIndex":9,"explanation":"x","meaning":"x","action":"x","urgency":"Soon"}],
         "priorities":[{"sectionIndex":2,"reason":"r","urgency":"Soon"}]}
        """;

    [Fact]
    public void Without_a_key_the_explainer_is_off()
    {
        Assert.False(Make(new FakeHandler(), key: null).IsEnabled);
        Assert.True(Make(new FakeHandler()).IsEnabled);
    }

    [Fact]
    public async Task A_good_answer_is_mapped_to_section_ids()
    {
        var handler = new FakeHandler { Body = GeminiAnswer(GoodInner) };

        var result = await Make(handler).ExplainAsync(Report());

        Assert.Equal("نظرة عامة", result.Overview);
        // index 1 = the section with SortOrder 1 (S2), index 2 = SortOrder 2 (S1); duplicates and unknown indexes are dropped
        Assert.Equal(2, result.Sections.Count);
        Assert.Equal(S2, result.Sections[0].SectionTypeId);
        Assert.Equal(S1, result.Sections[1].SectionTypeId);
        Assert.Equal("Immediate", result.Sections[1].Urgency);   // normalized from "immediate"
        Assert.Equal(S1, result.Priorities.Single().SectionTypeId);
    }

    [Fact]
    public async Task The_request_has_the_key_in_a_header_and_no_private_data()
    {
        var handler = new FakeHandler { Body = GeminiAnswer(GoodInner) };

        await Make(handler).ExplainAsync(Report());

        Assert.Equal("test-key", handler.LastKeyHeader);
        Assert.DoesNotContain("test-key", handler.LastUri!.ToString());
        Assert.Contains("gemini-test:generateContent", handler.LastUri.ToString());
        Assert.DoesNotContain("SECRET-ADDRESS-123", handler.LastRequestBody);
        Assert.DoesNotContain("31.9", handler.LastRequestBody);
        using var sent = JsonDocument.Parse(handler.LastRequestBody!);
        var userText = sent.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString();
        Assert.Contains("ملاحظة كهرباء", userText);          // the engineer's own words do go out
        Assert.Contains("responseMimeType", handler.LastRequestBody);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    public async Task Http_errors_are_transient_only_when_a_retry_can_help(HttpStatusCode status, bool transient)
    {
        var handler = new FakeHandler { Status = status, Body = """{"error":{"message":"x"}}""" };

        var ex = await Assert.ThrowsAsync<ExplainerException>(() => Make(handler).ExplainAsync(Report()));

        Assert.Equal(transient, ex.Transient);
    }

    [Fact]
    public async Task A_blocked_prompt_is_a_permanent_failure()
    {
        var handler = new FakeHandler { Body = """{"promptFeedback":{"blockReason":"SAFETY"}}""" };

        var ex = await Assert.ThrowsAsync<ExplainerException>(() => Make(handler).ExplainAsync(Report()));

        Assert.False(ex.Transient);
    }

    [Fact]
    public async Task An_answer_cut_by_the_token_limit_can_be_retried()
    {
        var handler = new FakeHandler { Body = GeminiAnswer("{\"overview\":", finish: "MAX_TOKENS") };

        var ex = await Assert.ThrowsAsync<ExplainerException>(() => Make(handler).ExplainAsync(Report()));

        Assert.True(ex.Transient);
    }

    [Fact]
    public async Task An_answer_that_is_not_the_expected_json_is_rejected()
    {
        var handler = new FakeHandler { Body = GeminiAnswer("not json at all") };

        await Assert.ThrowsAsync<ExplainerException>(() => Make(handler).ExplainAsync(Report()));
    }
}
