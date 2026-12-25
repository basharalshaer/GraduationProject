using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Models.Entities;
using Tafaqqad.Api.Models.Enums;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

/// K2 + K3: the engineer's own rough repair cost of a section with a problem.
[Collection(ApiCollection.Name)]
public class RepairCostTests
{
    private const string Electricity = "الكهرباء";
    private const string Plumbing = "السباكة";

    private readonly TafaqqadFactory _factory;
    public RepairCostTests(TafaqqadFactory factory) => _factory = factory;

    private record Draft(HttpClient Engineer, string Url, HttpClient Client, Guid BookingId);

    /// A draft where electricity is bad and the other four sections are fine: ready to be issued.
    private async Task<Draft> DraftWithBadElectricityAsync()
    {
        var client = await _factory.AddClientAsync();
        var office = await _factory.AddOfficeAsync();
        var engineerUser = await _factory.AddUserAsync(UserRole.Engineer, "Eng Cost");
        var booking = await _factory.AddBookingAsync(client, office, BookingStatus.InProgress);

        await _factory.QueryAsync(async db =>
        {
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
            return 0;
        });

        var http = _factory.CreateClientFor(engineerUser);
        var url = $"/api/engineer/inspections/{booking.Id}/report";
        (await http.PostAsync(url, null)).EnsureSuccessStatusCode();

        var report = await http.GetFromJsonAsync<JsonElement>(url);
        var sections = report.GetProperty("sections").EnumerateArray().Select(s =>
        {
            var bad = s.GetProperty("nameAr").GetString() == Electricity;
            return new
            {
                sectionTypeId = s.GetProperty("sectionTypeId").GetGuid(),
                rating = bad ? "Bad" : "Ok",
                notes = bad ? "أسلاك مكشوفة" : ""
            };
        }).ToList();
        (await http.PutAsJsonAsync(url, new { summary = "ملخص", sections })).EnsureSuccessStatusCode();
        return new Draft(http, url, _factory.CreateClientFor(client), booking.Id);
    }

    private static async Task<JsonElement> SectionAsync(Draft draft, string name)
    {
        var report = await draft.Engineer.GetFromJsonAsync<JsonElement>(draft.Url);
        return report.GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("nameAr").GetString() == name);
    }

    private static async Task<HttpResponseMessage> SaveCostAsync(Draft draft, string name, int? min, int? max)
    {
        var id = (await SectionAsync(draft, name)).GetProperty("sectionTypeId").GetGuid();
        return await draft.Engineer.PutAsJsonAsync($"{draft.Url}/sections/{id}/repair-cost", new { min, max });
    }

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_cost_is_saved_and_can_be_removed_and_the_score_does_not_change()
    {
        var draft = await DraftWithBadElectricityAsync();
        var before = (await draft.Engineer.GetFromJsonAsync<JsonElement>(draft.Url)).GetProperty("score").GetInt32();

        var saved = await SaveCostAsync(draft, Electricity, 200, 350);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(before, (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("score").GetInt32());
        var section = await SectionAsync(draft, Electricity);
        Assert.Equal(200, section.GetProperty("repairCostMin").GetInt32());
        Assert.Equal(350, section.GetProperty("repairCostMax").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await SaveCostAsync(draft, Electricity, null, null)).StatusCode);
        section = await SectionAsync(draft, Electricity);
        Assert.Equal(JsonValueKind.Null, section.GetProperty("repairCostMin").ValueKind);
        Assert.Equal(JsonValueKind.Null, section.GetProperty("repairCostMax").ValueKind);
    }

    [Theory]
    [InlineData(null, 100)]
    [InlineData(100, null)]
    [InlineData(0, 50)]
    [InlineData(200, 100)]
    [InlineData(1, 1_000_001)]
    public async Task A_half_or_wrong_range_is_refused(int? min, int? max)
    {
        var draft = await DraftWithBadElectricityAsync();
        await AssertCodeAsync(await SaveCostAsync(draft, Electricity, min, max), HttpStatusCode.BadRequest, "INVALID_COST");
    }

    [Fact]
    public async Task A_section_without_a_problem_can_not_have_a_cost()
    {
        var draft = await DraftWithBadElectricityAsync();
        await AssertCodeAsync(await SaveCostAsync(draft, "السباكة", 50, 80), HttpStatusCode.Conflict, "SECTION_HAS_NO_PROBLEM");
    }

    [Fact]
    public async Task The_cost_goes_away_when_the_problem_does()
    {
        var draft = await DraftWithBadElectricityAsync();
        (await SaveCostAsync(draft, Electricity, 200, 350)).EnsureSuccessStatusCode();

        var id = (await SectionAsync(draft, Electricity)).GetProperty("sectionTypeId").GetGuid();
        (await draft.Engineer.PutAsJsonAsync(draft.Url,
            new { sections = new[] { new { sectionTypeId = id, rating = "Ok" } } })).EnsureSuccessStatusCode();

        Assert.Equal(JsonValueKind.Null, (await SectionAsync(draft, Electricity)).GetProperty("repairCostMin").ValueKind);
    }

    [Fact]
    public async Task An_issued_report_keeps_its_cost_and_refuses_a_new_one()
    {
        var draft = await DraftWithBadElectricityAsync();
        (await SaveCostAsync(draft, Electricity, 200, 350)).EnsureSuccessStatusCode();
        (await draft.Engineer.PostAsync($"{draft.Url}/issue", null)).EnsureSuccessStatusCode();

        await AssertCodeAsync(await SaveCostAsync(draft, Electricity, 10, 20), HttpStatusCode.Conflict, "REPORT_ISSUED");
        Assert.Equal(200, (await SectionAsync(draft, Electricity)).GetProperty("repairCostMin").GetInt32());
    }

    /// Gives the plumbing a problem too, so the report has two sections that can have a cost.
    private static async Task BreakPlumbingAsync(Draft draft)
    {
        var id = (await SectionAsync(draft, Plumbing)).GetProperty("sectionTypeId").GetGuid();
        (await draft.Engineer.PutAsJsonAsync(draft.Url, new
        {
            sections = new[] { new { sectionTypeId = id, rating = "NeedsMaintenance", notes = "تسريب بسيط" } }
        })).EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> IssueAndViewAsync(Draft draft)
    {
        (await draft.Engineer.PostAsync($"{draft.Url}/issue", null)).EnsureSuccessStatusCode();
        return await draft.Client.GetFromJsonAsync<JsonElement>($"/api/client/bookings/{draft.BookingId}/report");
    }

    [Fact]
    public async Task The_client_sees_each_cost_and_the_total()
    {
        var draft = await DraftWithBadElectricityAsync();
        await BreakPlumbingAsync(draft);
        (await SaveCostAsync(draft, Electricity, 200, 350)).EnsureSuccessStatusCode();
        (await SaveCostAsync(draft, Plumbing, 50, 80)).EnsureSuccessStatusCode();

        var view = await IssueAndViewAsync(draft);

        var section = view.GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("nameAr").GetString() == Plumbing);
        Assert.Equal(50, section.GetProperty("repairCostMin").GetInt32());
        Assert.Equal(80, section.GetProperty("repairCostMax").GetInt32());
        var total = view.GetProperty("repairCost");
        Assert.Equal(250, total.GetProperty("min").GetInt32());
        Assert.Equal(430, total.GetProperty("max").GetInt32());
        Assert.False(total.GetProperty("isPartial").GetBoolean());
        Assert.Equal(RepairCosts.Notice, total.GetProperty("notice").GetString());

        var pdf = await draft.Client.GetAsync($"/api/reports/{view.GetProperty("id").GetGuid()}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
    }

    [Fact]
    public async Task A_problem_without_a_cost_makes_the_total_partial()
    {
        var draft = await DraftWithBadElectricityAsync();
        await BreakPlumbingAsync(draft);
        (await SaveCostAsync(draft, Electricity, 200, 350)).EnsureSuccessStatusCode();

        var total = (await IssueAndViewAsync(draft)).GetProperty("repairCost");

        Assert.Equal(200, total.GetProperty("min").GetInt32());
        Assert.True(total.GetProperty("isPartial").GetBoolean());
        Assert.Contains(RepairCosts.PartialNotice, total.GetProperty("notice").GetString());
    }

    [Fact]
    public async Task Without_any_cost_there_is_no_total()
    {
        var view = await IssueAndViewAsync(await DraftWithBadElectricityAsync());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("repairCost").ValueKind);
    }
}