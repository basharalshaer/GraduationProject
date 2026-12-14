using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Enums;

namespace Tafaqqad.Api.Services;

/// One report waiting for its AI explanation. NotifyClient is true for a report that was just issued:
/// the client is emailed when the PDF is final. A retry asked later by the engineer does not email again.
public readonly record struct AiExplanationJob(Guid ReportId, bool NotifyClient);

/// Reports waiting for their AI explanation. Issuing a report puts its id here and returns at once.
public interface IAiExplanationQueue
{
    void Enqueue(Guid reportId, bool notifyClient);
    IAsyncEnumerable<AiExplanationJob> ReadAllAsync(CancellationToken ct);
}

public class AiExplanationQueue : IAiExplanationQueue
{
    private readonly Channel<AiExplanationJob> _channel =
        Channel.CreateUnbounded<AiExplanationJob>(new UnboundedChannelOptions { SingleReader = true });

    public void Enqueue(Guid reportId, bool notifyClient) =>
        _channel.Writer.TryWrite(new AiExplanationJob(reportId, notifyClient));

    public IAsyncEnumerable<AiExplanationJob> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// Makes the AI explanation of issued reports in the background, one at a time (a free Gemini key has
/// small limits). A failure never touches the report: it stays issued and only AiStatus changes.
/// When it is done (explained or failed for good) it rebuilds the PDF and emails the client.
public class AiExplanationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IAiExplanationQueue _queue;
    private readonly IReportExplainer _explainer;
    private readonly IAppEmailSender _email;
    private readonly GeminiOptions _opt;
    private readonly ILogger<AiExplanationWorker> _log;

    public AiExplanationWorker(IServiceScopeFactory scopes, IAiExplanationQueue queue, IReportExplainer explainer,
        IAppEmailSender email, IOptions<GeminiOptions> options, ILogger<AiExplanationWorker> log)
    {
        _scopes = scopes;
        _queue = queue;
        _explainer = explainer;
        _email = email;
        _opt = options.Value;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_explainer.IsEnabled) await RequeuePendingAsync(stoppingToken);
        else _log.LogInformation("AI explanation is off (no Gemini:ApiKey set).");

        try
        {
            await foreach (var job in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await ProcessAsync(job, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Unexpected error while explaining report {ReportId}", job.ReportId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
    }

    /// After a restart: pick up the reports that were still waiting. Their client email was not sent yet.
    private async Task RequeuePendingAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var ids = await db.InspectionReports.AsNoTracking()
                .Where(r => r.AiStatus == AiExplanationStatus.Pending && r.Status == ReportStatus.Issued)
                .Select(r => r.Id).ToListAsync(ct);
            foreach (var id in ids) _queue.Enqueue(id, notifyClient: true);
            if (ids.Count > 0) _log.LogInformation("{Count} report(s) were waiting for an AI explanation.", ids.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Could not look for reports waiting for an AI explanation.");
        }
    }

    private async Task ProcessAsync(AiExplanationJob job, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var reportId = job.ReportId;

        var report = await ReportViewQuery.FindAsync(db, r => r.Id == reportId && r.Status == ReportStatus.Issued);
        if (report is null)
        {
            _log.LogWarning("Report {ReportId} is not issued or does not exist: no AI explanation.", reportId);
            return;
        }

        var explained = false;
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
                explained = true;
                break;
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

        if (!explained)
        {
            await db.InspectionReports.Where(r => r.Id == reportId).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.AiStatus, AiExplanationStatus.Failed)
                .SetProperty(r => r.AiAttempts, Math.Max(1, _opt.MaxAttempts)), ct);
            _log.LogError(lastError, "AI explanation for {ReportNo} failed for good. The report stays issued; the engineer can retry.", report.ReportNo);
        }

        await FinishAsync(scope.ServiceProvider, db, job, explained, ct);
    }

    /// The report is final now (with or without the explanation): make its PDF and tell the client.
    private async Task FinishAsync(IServiceProvider services, AppDbContext db, AiExplanationJob job, bool explained, CancellationToken ct)
    {
        if (explained)
        {
            // The PDF made at issue time has no explanation: forget it so the next build includes it
            try
            {
                await db.InspectionReports.Where(r => r.Id == job.ReportId)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.PdfUrl, (string?)null), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Could not reset the PDF of report {ReportId}", job.ReportId);
            }
        }

        // Build it now so the first download is instant (the download endpoint also builds it when asked)
        try
        {
            await services.GetRequiredService<IReportPdfService>().EnsurePdfAsync(job.ReportId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Could not create the PDF of report {ReportId}", job.ReportId);
        }

        if (!job.NotifyClient) return;
        try
        {
            var info = await db.InspectionReports.AsNoTracking()
                .Where(r => r.Id == job.ReportId)
                .Select(r => new { r.ReportNo, r.OverallScore, r.Booking.Client.Email, r.Booking.Client.FullName })
                .FirstOrDefaultAsync(ct);
            if (info is null) return;
            await _email.SendAsync(info.Email, ReportMessages.ClientReadySubject,
                ReportMessages.ClientReadyBody(info.FullName, info.ReportNo, info.OverallScore, explained));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Could not email the client about report {ReportId}", job.ReportId);
        }
    }
}

/// The email the client gets when the report is ready.
public static class ReportMessages
{
    public const string ClientReadySubject = "تقرير فحص العقار جاهز - تفقّد";

    public static string ClientReadyBody(string fullName, string reportNo, int? score, bool withExplanation)
    {
        var nl = Environment.NewLine;
        var body = $"مرحباً {fullName}،{nl}" +
                   $"تقرير فحص العقار جاهز. رقم التقرير: {reportNo}، التقييم العام: {score}/100.{nl}" +
                   "يمكنك الاطلاع عليه من صفحة حجوزاتي، ويسعدنا تقييمك للمكتب.";
        if (withExplanation)
            body += $"{nl}يتضمن التقرير شرحاً مفصلاً لنتائج الفحص أُعدّ بمساعدة الذكاء الاصطناعي، ويمكنك تنزيله بصيغة PDF.";
        return body;
    }
}
