using Microsoft.EntityFrameworkCore;
using Tafaqqad.Api.Data;

namespace Tafaqqad.Api.Infrastructure;

public static class SqlLocks
{
    /// Takes an exclusive SQL Server application lock named `resource`.
    /// It is held until the current transaction ends (commit, rollback or dispose).
    /// Must be called inside a transaction. Returns false if it waited longer than timeoutMs.
    public static async Task<bool> TryAcquireAsync(AppDbContext db, string resource, int timeoutMs = 10_000)
    {
        var result = (await db.Database.SqlQuery<int>($@"
            DECLARE @result int;
            EXEC @result = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive',
                                         @LockOwner = 'Transaction', @LockTimeout = {timeoutMs};
            SELECT @result AS [Value];").ToListAsync()).Single();

        return result >= 0;   // 0 = granted at once, 1 = granted after waiting, negative = timeout or error
    }
}