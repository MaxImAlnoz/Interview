using System.Text.Json;
using InterviewForge.Application.Ai;
using InterviewForge.Infrastructure.Queue;
using Npgsql;

namespace InterviewForge.Infrastructure.Worker;

/// <summary>
/// build_report (§12.5, §15.5–15.6; патч P11): текстовая часть отчёта. Детерминированная часть и интервью (`completed`) от неё не зависят.
/// Три шага: короткая tx (аренда + чтение snapshot) → AI вне транзакции → tx применения
/// (lock interview → lock строки отчёта → lock своего job → сохранить текст → Succeed). Порядок блокировок — как в P11.
/// События SSE не публикуются: в контракте §14.1 нет событий отчёта, клиент узнаёт о тексте через GET report (narrative_status).
/// НЕ компилировалось с реальным Npgsql — SQL и сценарии проверены tools/build_report_verify.py.
/// </summary>
public class BuildReportHandler(NpgsqlDataSource db, IReportProvider ai, string workerId) : IJobHandler
{
    /// <summary>Верхняя граница длины текста: длиннее — невалидный ответ AI (ошибка попытки).</summary>
    public const int MaxNarrativeChars = 8000;

    public string JobType => "build_report";

    public async Task HandleAsync(ClaimedJob job, CancellationToken ct)
    {
        var interviewId = job.InterviewId ?? throw new InvalidOperationException("build_report без interview_id");
        var version = ReadVersion(job.Payload);

        // ── шаг 1: аренда + snapshot (короткая tx без блокировок) ──
        string snapshot;
        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            if (!await Tx.LeaseValidAsync(conn, tx, job, workerId, ct)) { await tx.RollbackAsync(ct); return; }
            string? status = null; snapshot = "";
            await using (var cmd = Tx.Cmd(conn, tx, BuildReportJobsSql.ReadReport, ("interviewId", interviewId), ("version", version)))
            {
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct)) { snapshot = r.GetString(0); status = r.GetString(1); }
            }
            if (status is null) throw new InvalidOperationException($"Отчёт {interviewId} v{version} не найден");
            if (status != "pending")                    // уже ready/unavailable: повторная доставка — no-op
            {
                await SucceedOrRollbackAsync(conn, tx, job, ct);
                return;
            }
            await tx.CommitAsync(ct);
        }

        // ── шаг 2: AI вне транзакции; исключение = ошибка попытки ──
        var result = await ai.BuildNarrativeAsync(new NarrativeRequest(interviewId, version, snapshot) { JobId = job.Id }, ct);
        var text = result?.Text?.Trim();
        if (string.IsNullOrEmpty(text)) throw new InvalidAiResponseException("Пустой текст отчёта");
        if (text.Length > MaxNarrativeChars) throw new InvalidAiResponseException($"Текст отчёта длиннее {MaxNarrativeChars} символов");

        // ── шаг 3: применение; порядок блокировок: interview → отчёт → job ──
        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            await Tx.LockInterviewAsync(conn, tx, interviewId, ct);
            string? status = null;
            await using (var cmd = Tx.Cmd(conn, tx, BuildReportJobsSql.LockReport, ("interviewId", interviewId), ("version", version)))
                status = (string?)await cmd.ExecuteScalarAsync(ct);
            await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.LeaseLock, ("id", job.Id), ("worker", workerId), ("leaseToken", job.LeaseToken)))
                if (await cmd.ExecuteScalarAsync(ct) is null) { await tx.RollbackAsync(ct); return; }      // аренда потеряна: результат не применяется

            if (status == "pending")
                await Tx.ExecAsync(conn, tx, BuildReportJobsSql.SaveNarrative, ct, ("narrative", text), ("interviewId", interviewId), ("version", version));
            // status != pending (ready/unavailable, отчёта нет): текст не применяется, задание всё равно завершается
            await SucceedOrRollbackAsync(conn, tx, job, ct);
        }
    }

    /// <summary>
    /// Dead-letter (§12.5): narrative_status = unavailable + причина; детерминированная часть остаётся доступной. Идемпотентно, всегда handled_at.
    /// Не трогает отчёт, если текст уже ready (job мог умереть уже после успешного применения другой попыткой).
    /// </summary>
    public async Task HandleDeadAsync(ClaimedJob job, CancellationToken ct)
    {
        var interviewId = job.InterviewId ?? throw new InvalidOperationException("build_report без interview_id");
        var version = ReadVersion(job.Payload);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await Tx.LockInterviewAsync(conn, tx, interviewId, ct);
        await using (var cmd = Tx.Cmd(conn, tx, BuildReportJobsSql.LockReport, ("interviewId", interviewId), ("version", version)))
            await cmd.ExecuteScalarAsync(ct);
        string error;
        await using (var cmd = Tx.Cmd(conn, tx, BuildReportJobsSql.JobLastError, ("id", job.Id)))
            error = (string?)await cmd.ExecuteScalarAsync(ct) ?? "build_report: попытки исчерпаны";
        await Tx.ExecAsync(conn, tx, BuildReportJobsSql.MarkUnavailable, ct, ("error", error), ("interviewId", interviewId), ("version", version));
        await Tx.ExecAsync(conn, tx, JobQueueSql.MarkHandled, ct, ("id", job.Id));
        await tx.CommitAsync(ct);
    }

    internal static int ReadVersion(string payload)
    {
        using var doc = JsonDocument.Parse(payload);
        return doc.RootElement.GetProperty("reportVersion").GetInt32();
    }

    private async Task SucceedOrRollbackAsync(NpgsqlConnection conn, NpgsqlTransaction tx, ClaimedJob job, CancellationToken ct)
    {
        if (await Tx.FencedAsync(conn, tx, JobQueueSql.Succeed, job, workerId, ct)) await tx.CommitAsync(ct);
        else await tx.RollbackAsync(ct);       // аренда потеряна (§11.5)
    }
}

/// <summary>Повторная генерация текстовой части (§15.7). Snapshot и Evidence не меняются: новая версия — копия детерминированной части.</summary>
public class ReportService(NpgsqlDataSource db, WorkerOptions options)
{
    public enum RegenerateOutcome { Started, AlreadyPending, NotCompleted, NoReport }

    /// <summary>Возвращает исход и версию, по которой идёт или пойдёт генерация (для AlreadyPending — уже ожидающая).</summary>
    public async Task<(RegenerateOutcome Outcome, int Version)> RegenerateNarrativeAsync(Guid interviewId, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // lock interview (первый в порядке блокировок) → проверка completed
        string? status;
        await using (var cmd = Tx.Cmd(conn, tx, BuildReportJobsSql.LockInterviewStatus, ("id", interviewId))) status = (string?)await cmd.ExecuteScalarAsync(ct);
        if (status != "completed") { await tx.RollbackAsync(ct); return (RegenerateOutcome.NotCompleted, 0); }

        int latest; string latestStatus;
        await using (var cmd = Tx.Cmd(conn, tx, BuildReportJobsSql.LatestReport, ("interviewId", interviewId)))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) { await tx.RollbackAsync(ct); return (RegenerateOutcome.NoReport, 0); }
            latest = r.GetInt32(0); latestStatus = r.GetString(1);
        }
        // двойной запрос не плодит версии: если последняя версия ещё ждёт текста — ничего не делаем
        if (latestStatus == "pending") { await tx.RollbackAsync(ct); return (RegenerateOutcome.AlreadyPending, latest); }

        int next;
        await using (var cmd = Tx.Cmd(conn, tx, BuildReportJobsSql.InsertNextVersion, ("interviewId", interviewId), ("fromVersion", latest)))
            next = (int)(await cmd.ExecuteScalarAsync(ct))!;

        // новый dedupe_key (не переиспользует старый, §15.7)
        await using (var e = new NpgsqlCommand(JobQueueSql.Enqueue, conn, tx))
        {
            e.Parameters.AddWithValue("jobType", "build_report");
            e.Parameters.AddWithValue("interviewId", interviewId);
            e.Parameters.AddWithValue("payload", $$"""{"reportVersion":{{next}}}""");
            e.Parameters.AddWithValue("dedupeKey", $"build_report:{interviewId}:{next}");
            e.Parameters.AddWithValue("maxAttempts", options.BuildReportMaxAttempts);
            e.Parameters.Add(new NpgsqlParameter("runAfter", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = DBNull.Value });
            await e.ExecuteScalarAsync(ct);
        }
        await tx.CommitAsync(ct);
        return (RegenerateOutcome.Started, next);
    }
}
