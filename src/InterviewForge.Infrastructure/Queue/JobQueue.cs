using InterviewForge.Domain.Rules;
using Npgsql;
using NpgsqlTypes;

namespace InterviewForge.Infrastructure.Queue;

public record ClaimedJob(Guid Id, string JobType, string Payload, string Status, int Attempts, int MaxAttempts, long LeaseToken, Guid? InterviewId)
{
    /// <summary>true — задание исчерпало попытки при захвате просроченной аренды: выполнять нельзя, нужен dead-letter handler.</summary>
    public bool IsDead => Status == "dead";

    /// <summary>true — это повторный захват после первой аренды; клиенты SSE могут сбросить временный вывод генерации.</summary>
    public bool IsRetry => LeaseToken > 1;
}

/// <summary>Часть очереди, нужная циклу Worker (WorkerLoop): выделена, чтобы цикл проверялся на фейковой очереди без БД.</summary>
public interface IJobQueue
{
    Task<ClaimedJob?> ClaimAsync(TimeSpan lease, CancellationToken ct = default);
    /// <returns>false = аренда потеряна.</returns>
    Task<bool> HeartbeatAsync(ClaimedJob j, TimeSpan lease, CancellationToken ct = default);
    /// <returns>итоговый статус ("pending" | "dead") или null, если аренда потеряна.</returns>
    Task<string?> FailAsync(ClaimedJob j, string error, CancellationToken ct = default);
}

/// <summary>
/// Тонкая обёртка над JobQueueSql (Npgsql). НЕ компилировалась в среде без NuGet — SQL проверен tools/queue_verify.py,
/// сам класс нужно собрать и прогнать у себя (тесты этапа 4 в Infrastructure.Tests).
/// </summary>
public class JobQueue : IJobQueue
{
    private readonly NpgsqlDataSource _db;
    private readonly string _worker;
    private readonly Random _rng = Random.Shared;       // потокобезопасный: JobQueue делят несколько циклов WorkerLoop

    public JobQueue(NpgsqlDataSource db, string workerId) { _db = db; _worker = workerId; }

    public async Task<ClaimedJob?> ClaimAsync(TimeSpan lease, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(JobQueueSql.Claim);
        cmd.Parameters.AddWithValue("worker", _worker);
        cmd.Parameters.AddWithValue("leaseSeconds", lease.TotalSeconds);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new ClaimedJob(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5),
            r.GetInt64(6), r.IsDBNull(7) ? null : r.GetGuid(7));
    }

    /// <summary>false = аренда потеряна.</summary>
    public Task<bool> HeartbeatAsync(ClaimedJob j, TimeSpan lease, CancellationToken ct = default)
        => FencedAsync(JobQueueSql.Heartbeat, j, ct, ("leaseSeconds", lease.TotalSeconds));

    public Task<bool> SucceedAsync(ClaimedJob j, CancellationToken ct = default)
        => FencedAsync(JobQueueSql.Succeed, j, ct);

    public Task<bool> DeferAsync(ClaimedJob j, TimeSpan delay, CancellationToken ct = default)
        => FencedAsync(JobQueueSql.Defer, j, ct, ("delaySeconds", delay.TotalSeconds));

    /// <returns>итоговый статус ("pending" | "dead") или null, если аренда потеряна.</returns>
    public async Task<string?> FailAsync(ClaimedJob j, string error, CancellationToken ct = default)
    {
        var backoff = Backoff.Delay(j.Attempts + 1, _rng.NextDouble());
        await using var cmd = _db.CreateCommand(JobQueueSql.Fail);
        AddFence(cmd, j);
        cmd.Parameters.AddWithValue("backoffSeconds", backoff.TotalSeconds);
        cmd.Parameters.AddWithValue("error", error);
        return (string?)await cmd.ExecuteScalarAsync(ct);
    }

    /// <returns>id нового задания или null, если задание с таким dedupe_key уже есть.</returns>
    public async Task<Guid?> EnqueueAsync(string jobType, Guid? interviewId, string payloadJson, string dedupeKey, int maxAttempts,
        DateTimeOffset? runAfter = null, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(JobQueueSql.Enqueue);
        cmd.Parameters.AddWithValue("jobType", jobType);
        cmd.Parameters.Add(new NpgsqlParameter("interviewId", NpgsqlDbType.Uuid) { Value = (object?)interviewId ?? DBNull.Value });
        cmd.Parameters.AddWithValue("payload", payloadJson);
        cmd.Parameters.AddWithValue("dedupeKey", dedupeKey);
        cmd.Parameters.AddWithValue("maxAttempts", maxAttempts);
        cmd.Parameters.Add(new NpgsqlParameter("runAfter", NpgsqlDbType.TimestampTz) { Value = (object?)runAfter ?? DBNull.Value });
        return (Guid?)await cmd.ExecuteScalarAsync(ct);
    }

    public async Task MarkHandledAsync(Guid jobId, CancellationToken ct = default)
    {
        await using var cmd = _db.CreateCommand(JobQueueSql.MarkHandled);
        cmd.Parameters.AddWithValue("id", jobId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private void AddFence(NpgsqlCommand cmd, ClaimedJob j)
    {
        cmd.Parameters.AddWithValue("id", j.Id);
        cmd.Parameters.AddWithValue("leaseToken", j.LeaseToken);
        cmd.Parameters.AddWithValue("worker", _worker);
    }

    private async Task<bool> FencedAsync(string sql, ClaimedJob j, CancellationToken ct, params (string Name, object Value)[] extra)
    {
        await using var cmd = _db.CreateCommand(sql);
        AddFence(cmd, j);
        foreach (var (n, v) in extra) cmd.Parameters.AddWithValue(n, v);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }
}
