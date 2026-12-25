using Microsoft.Extensions.Options;

namespace Tafaqqad.Api.Services;

/// Task 2: runs BookingExpiryService when the app starts and then every hour (BookingExpiry:CheckEveryMinutes).
public class BookingExpiryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly BookingExpiryOptions _opt;
    private readonly ILogger<BookingExpiryWorker> _log;

    public BookingExpiryWorker(IServiceScopeFactory scopes, IOptions<BookingExpiryOptions> options,
        ILogger<BookingExpiryWorker> log)
    {
        _scopes = scopes;
        _opt = options.Value;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_opt.Enabled)
        {
            _log.LogInformation("Booking expiry is off (BookingExpiry:Enabled is false).");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, _opt.CheckEveryMinutes)));
        try
        {
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            // A worker lives as long as the app, but a DbContext must not: a new scope for every run
            using var scope = _scopes.CreateScope();
            var closed = await scope.ServiceProvider.GetRequiredService<BookingExpiryService>().RunAsync(ct);
            if (closed > 0) _log.LogInformation("{Count} booking(s) closed: nobody replied in time.", closed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "The booking expiry run failed; it is tried again on the next run.");
        }
    }
}
