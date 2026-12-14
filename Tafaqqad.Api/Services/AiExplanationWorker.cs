using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

/// Reports waiting for their AI explanation. Issuing a report puts its id here and returns at once.
public interface IAiExplanationQueue
{
    void Enqueue(Guid reportId);
    IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct);
}

public class AiExplanationQueue : IAiExplanationQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    public void Enqueue(Guid reportId) => _channel.Writer.TryWrite(reportId);
    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// Makes the AI explanation of issued reports in the background, one at a time (a free Gemini key has
/// small limits). A failure never touches the report: it stays issued and only AiStatus changes.
public class AiExplanationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IAiExplanationQueue _queue;
    private readonly IReportExplainer _explainer;
    private readonly GeminiOptions _opt;
    private readonly ILogger<AiExplanationWorker> _log;

    public AiExplanationWorker(IServiceScopeFactory scopes, IAiExplanationQueue queue, IReportExplainer explainer,
        IOptions<GeminiOptions> options, ILogger<AiExplanationWorker> log)
    {
        _scopes = scopes;
        _queue = queue;
        _explainer = explainer;
        _opt = options.Value;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_explainer.IsEnabled)
        {
            _log.LogInformation("AI explanation is off (no Gemini:ApiKey set).");
            return;
        }

        await RequeuePendingAsync(stoppingToken);

        try
        {
            await foreach (var reportId in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await ProcessAsync(reportId, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Unexpected error while explaining report {ReportId}", reportId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
    }

    /// After a restart: pick up the reports that were still waiting.
    private async Task RequeuePendingAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var ids = await db.InspectionReports.AsNoTracking()
                .Where(r => r.AiStatus == AiExplanationStatus.Pending && r.Status == ReportStatus.Issued)
                .Select(r => r.Id).ToListAsync(ct);
            foreach (var id in ids) _queue.Enqueue(id);
            if (ids.Count > 0) _log.LogInformation("{Count} report(s) were waiting for an AI explanation.", ids.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Could not look for reports waiting for an AI explanation.");
        }
    }

    private async Task ProcessAsync(Guid reportId, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var report = await ReportViewQuery.FindAsync(db, r => r.Id == reportId && r.Status == ReportStatus.Issued);
        if (report is null)
        {
            _log.LogWarning("Report {ReportId} is not issued or does not exist: no AI explanation.", reportId);
            return;
        }

        Exception? lastError = null;
        for (var attempt = 1; attempt <= Math.Max(1, _opt.MaxAttempts); attempt++)
        {
            try
            {
                var explanation = await _explainer.ExplainAsync(report, ct);
                var json = JsonSerializer.Serialize(explanation, new JsonSerializerOptions
                {
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
                await db.InspectionReports.Where(r => r.Id == reportId).ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.AiStatus, AiExplanationStatus.Ready)
                    .SetProperty(r => r.AiExplanationJson, json)
                    .SetProperty(r => r.AiModel, _explainer.ModelName)
                    .SetProperty(r => r.AiGeneratedAt, DateTime.UtcNow)
                    .SetProperty(r => r.AiAttempts, attempt), ct);
                _log.LogInformation("AI explanation ready for {ReportNo} (attempt {Attempt}).", report.ReportNo, attempt);
                return;
            }
            catch (ExplainerException ex)
            {
                lastError = ex;
                _log.LogWarning("AI explanation for {ReportNo} failed (attempt {Attempt}): {Message}",
                    report.ReportNo, attempt, ex.Message);
                if (!ex.Transient || attempt >= _opt.MaxAttempts) break;
                await Task.Delay(TimeSpan.FromSeconds(_opt.RetryDelaySeconds * attempt), ct);
            }
        }

        await db.InspectionReports.Where(r => r.Id == reportId).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.AiStatus, AiExplanationStatus.Failed)
            .SetProperty(r => r.AiAttempts, Math.Max(1, _opt.MaxAttempts)), ct);
        _log.LogError(lastError, "AI explanation for {ReportNo} failed for good. The report stays issued; the engineer can retry.", report.ReportNo);
    }
}
