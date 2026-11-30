using System.Data.Common;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kept.Api.Sources.Sync;

public sealed record ClaimedJob(string Key, Guid OrgId, Guid? ConnectionId);

/// <summary>
/// The Postgres-backed lease behind every background job. A replica takes a due job with one
/// <c>UPDATE … WHERE key = (SELECT … FOR UPDATE SKIP LOCKED)</c>, so two replicas never run the same job; a lease that
/// outlives a crashed replica expires and the job is picked up again. Runs across orgs, so it is plain SQL.
/// </summary>
public sealed class JobLeases(KeptDbContext db)
{
    /// <summary>Makes sure every organisation has its policy-clock, notify, morning-message and routines jobs.</summary>
    public Task EnsureOrgJobsAsync(DateTimeOffset now, CancellationToken ct) =>
        ExecuteAsync("""
            INSERT INTO job_leases (key, org_id, next_run_at, failures)
            SELECT prefix || id::text, id, @now, 0 FROM organisations CROSS JOIN (VALUES ('policies:'), ('notify:'), ('morning:'), ('routines:')) AS jobs(prefix)
            ON CONFLICT (key) DO NOTHING
            """, ct, ("now", now));

    /// <summary>Takes the most overdue job whose lease is free, or <paramref name="key"/> when given (run now, due or not).</summary>
    public async Task<ClaimedJob?> ClaimAsync(string owner, DateTimeOffset now, TimeSpan lease, CancellationToken ct, string? key = null)
    {
        var sql = $"""
            UPDATE job_leases SET lease_owner = @owner, lease_until = @until
            WHERE key = (
                SELECT key FROM job_leases
                WHERE (lease_until IS NULL OR lease_until < @now) AND {(key is null ? "next_run_at <= @now" : "key = @key")}
                ORDER BY next_run_at
                LIMIT 1
                FOR UPDATE SKIP LOCKED)
            RETURNING key, org_id, connection_id
            """;
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            (string, object)[] parameters = key is null
                ? [("owner", owner), ("until", now + lease), ("now", now)]
                : [("owner", owner), ("until", now + lease), ("now", now), ("key", key)];
            await using var command = Command(sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return null;
            }

            return new ClaimedJob(reader.GetString(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2));
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>Releases the lease and schedules the next run. Only the lease holder can.</summary>
    public Task CompleteAsync(string key, string owner, DateTimeOffset now, DateTimeOffset next, string? error, CancellationToken ct) =>
        ExecuteAsync("""
            UPDATE job_leases
            SET lease_owner = NULL, lease_until = NULL, last_run_at = @now, next_run_at = @next,
                last_error = @error, failures = CASE WHEN @failed THEN failures + 1 ELSE 0 END
            WHERE key = @key AND lease_owner = @owner
            """, ct, ("now", now), ("next", next), ("error", (object?)error ?? DBNull.Value), ("failed", error is not null), ("key", key), ("owner", owner));

    public async Task<int> FailuresAsync(string key, CancellationToken ct) =>
        await db.JobLeases.IgnoreQueryFilters([KeptDbContext.OrgFilter]).Where(j => j.Key == key).Select(j => j.Failures).SingleOrDefaultAsync(ct);

    private async Task ExecuteAsync(string sql, CancellationToken ct, params (string Name, object Value)[] parameters)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = Command(sql, parameters);
            await command.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private DbCommand Command(string sql, params (string Name, object Value)[] parameters)
    {
        var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        foreach (var (name, value) in parameters)
        {
            var p = command.CreateParameter();
            p.ParameterName = name;
            p.Value = value is DateTimeOffset d ? d.ToUniversalTime() : value;
            command.Parameters.Add(p);
        }

        return command;
    }
}
