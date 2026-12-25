using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;
using Tafaqqad.Api.Models.Entities;

namespace Tafaqqad.Api.Services;

/// Task 7: locks an email address for 15 minutes after 5 wrong passwords in a row.
/// The rate limiter counts per IP; this counts per account, so an attack from many IPs is stopped too.
public class LoginGuard
{
    public const int MaxFailures = 5;
    public const int LockMinutes = 15;

    private readonly AppDbContext _db;
    public LoginGuard(AppDbContext db) => _db = db;

    public static string KeyFor(string email) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())));

    /// Seconds until the lock ends, or null if the email isn't locked.
    public async Task<int?> LockedForAsync(string key)
    {
        var until = await _db.LoginThrottles.AsNoTracking()
            .Where(t => t.EmailHash == key).Select(t => t.LockedUntil).FirstOrDefaultAsync();
        if (until is null) return null;

        var seconds = (int)Math.Ceiling((until.Value - DateTime.UtcNow).TotalSeconds);
        return seconds > 0 ? seconds : null;
    }

    /// Counts one wrong password. Returns the lock time in seconds if this one locked the email, else null.
    /// Call it while holding the login lock of this email, and only when it isn't locked already.
    public async Task<int?> RecordFailureAsync(string key)
    {
        var now = DateTime.UtcNow;
        var row = await _db.LoginThrottles.FirstOrDefaultAsync(t => t.EmailHash == key);

        if (row is null)
        {
            // Rows are useless after a while: clean up when a new one is added, so the table stays small
            var old = now.AddDays(-1);
            await _db.LoginThrottles.Where(t => t.LastFailedAt < old).ExecuteDeleteAsync();

            row = new LoginThrottle { EmailHash = key };
            _db.LoginThrottles.Add(row);
        }
        else if (row.LockedUntil is not null || row.LastFailedAt < now.AddMinutes(-LockMinutes))
        {
            // The last lock ended, or the last mistake was long ago: start counting again
            row.FailedCount = 0;
            row.LockedUntil = null;
        }

        row.FailedCount++;
        row.LastFailedAt = now;
        if (row.FailedCount >= MaxFailures) row.LockedUntil = now.AddMinutes(LockMinutes);

        await _db.SaveChangesAsync();
        return row.LockedUntil is null ? null : LockMinutes * 60;
    }

    /// The right password, or a new one from the email link: forget the mistakes.
    public Task ClearAsync(string email)
    {
        var key = KeyFor(email);
        return _db.LoginThrottles.Where(t => t.EmailHash == key).ExecuteDeleteAsync();
    }
}
