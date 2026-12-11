using System.Collections.Concurrent;
using Tafaqqad.Api.Services;

namespace Tafaqqad.Api.Tests;

public sealed record SentEmail(string To, string Subject, string Body);

/// Replaces the real email sender in the tests: keeps every email in memory so a test can check who got one.
public sealed class FakeEmailSender : IAppEmailSender
{
    private readonly ConcurrentQueue<SentEmail> _sent = new();

    public Task SendAsync(string to, string subject, string body)
    {
        _sent.Enqueue(new SentEmail(to, subject, body));
        return Task.CompletedTask;
    }

    public IReadOnlyList<SentEmail> SentTo(string to) =>
        _sent.Where(e => string.Equals(e.To, to, StringComparison.OrdinalIgnoreCase)).ToList();
}
