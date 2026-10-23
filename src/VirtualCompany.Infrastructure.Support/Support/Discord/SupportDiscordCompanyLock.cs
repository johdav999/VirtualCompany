using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Support;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

internal static class SupportDiscordCompanyLock
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> TestLocks = new();
    public static async Task<IAsyncDisposable> AcquireAsync(VirtualCompanyDbContext db, Guid company, CancellationToken ct, int timeoutMs = 10000)
    {
        if (!db.Database.IsSqlServer())
        {
            var gate = TestLocks.GetOrAdd(company, _ => new(1, 1));
            if (!await gate.WaitAsync(timeoutMs, ct)) throw new SupportDiscordException("discord_busy", "Support synchronisation is busy. Retry the same operation.", true);
            return new TestLease(gate);
        }
        // A dedicated session lock spans the committed attempt checkpoint and
        // provider call. It is shared by configuration, ingestion and delivery.
        var connection = new SqlConnection(db.Database.GetConnectionString());
        try
        {
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@name,@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=@timeout; SELECT @r;";
            command.Parameters.AddWithValue("@name", "vc:support-discord:" + company.ToString("N"));
            command.Parameters.AddWithValue("@timeout", timeoutMs);
            if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) < 0) throw new SupportDiscordException("discord_busy", "Support synchronisation is busy. Retry the same operation.", true);
            return new SqlLease(connection, "vc:support-discord:" + company.ToString("N"));
        }
        catch { await connection.DisposeAsync(); throw; }
    }
    private sealed class TestLease(SemaphoreSlim gate) : IAsyncDisposable
    { public ValueTask DisposeAsync() { gate.Release(); return ValueTask.CompletedTask; } }
    private sealed class SqlLease(SqlConnection connection, string resource) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "EXEC sys.sp_releaseapplock @Resource=@name,@LockOwner='Session';";
                command.Parameters.AddWithValue("@name", resource);
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch { SqlConnection.ClearPool(connection); }
            finally { await connection.DisposeAsync(); }
        }
    }
}
