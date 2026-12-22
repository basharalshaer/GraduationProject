namespace Tafaqqad.Api.Services;

public record PaymentGatewayResult(bool Success, string? Reference, string? Error);

/// The payment provider. The controller only knows this interface, so a real provider
/// (e.g. a local bank or card gateway) can replace the fake one in Program.cs.
public interface IPaymentGateway
{
    /// Charges the amount. The same idempotencyKey must never charge twice.
    Task<PaymentGatewayResult> ChargeAsync(Guid idempotencyKey, decimal amount, string method,
        CancellationToken ct = default);
    /// PC1: gives back part or all of a charge. The same idempotencyKey must never refund twice.
    Task<PaymentGatewayResult> RefundAsync(Guid idempotencyKey, string? chargeReference, decimal amount,
        CancellationToken ct = default);
}

/// Development gateway: no real money moves. method "test-decline" simulates a declined payment.
public class FakePaymentGateway : IPaymentGateway
{
    private readonly ILogger<FakePaymentGateway> _log;
    public FakePaymentGateway(ILogger<FakePaymentGateway> log) => _log = log;

    public Task<PaymentGatewayResult> ChargeAsync(Guid idempotencyKey, decimal amount, string method,
        CancellationToken ct = default)

    {
        if (method == "test-decline")
        {
            _log.LogInformation("FAKE PAYMENT declined | key {Key} | {Amount} JOD", idempotencyKey, amount);
            return Task.FromResult(new PaymentGatewayResult(false, null, "Declined by the test gateway."));
        }

        // Same key -> same reference, like a real idempotent gateway
        var reference = $"FAKE-{idempotencyKey:N}";
        _log.LogInformation("FAKE PAYMENT ok | key {Key} | {Amount} JOD | {Method} | ref {Ref}",
            idempotencyKey, amount, method, reference);
        return Task.FromResult(new PaymentGatewayResult(true, reference, null));
    }
    public Task<PaymentGatewayResult> RefundAsync(Guid idempotencyKey, string? chargeReference, decimal amount,
    CancellationToken ct = default)
    {
        if (chargeReference is null)
            return Task.FromResult(new PaymentGatewayResult(false, null, "Unknown charge."));

        // Same key -> same reference, so a retry never refunds twice
        var reference = $"FAKE-REFUND-{idempotencyKey:N}";
        _log.LogInformation("FAKE REFUND ok | key {Key} | {Amount} JOD | charge {Charge} | ref {Ref}",
            idempotencyKey, amount, chargeReference, reference);
        return Task.FromResult(new PaymentGatewayResult(true, reference, null));
    }
}