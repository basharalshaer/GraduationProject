namespace Tafaqqad.Api.Models.Entities;

/// Task 7: the failed logins of one email address. It is kept by email and not on User, so an email with no
/// account is locked exactly like a real one and nobody can discover which emails are registered.
public class LoginThrottle
{
    public string EmailHash { get; set; } = string.Empty;   // SHA-256 of the email (LoginGuard.KeyFor)
    public int FailedCount { get; set; }
    public DateTime LastFailedAt { get; set; }
    public DateTime? LockedUntil { get; set; }
}
