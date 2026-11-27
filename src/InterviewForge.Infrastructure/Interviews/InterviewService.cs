using InterviewForge.Domain.Rules;
using InterviewForge.Infrastructure.Queue;
using Npgsql;
using NpgsqlTypes;

namespace InterviewForge.Infrastructure.Interviews;

public class ConflictException(string message) : Exception(message);
public class SubscriptionLimitException(string message) : Exception(message);

public record CreateInterviewRequest(Guid ProfileId, Guid ClientRequestId, string ProfileSnapshotJson,
    IReadOnlyList<CoverageGoal> Goals, int MaxTurns, int ReserveTurns, int GenerateTurnMaxAttempts, string ConfigJson, Guid? UserId = null);

public record CreateResult(Guid InterviewId, bool Created);
public record AcceptResult(Guid AnswerId, bool Replayed);
public enum FinishOutcome { Finishing, Failed, AlreadyFinishingOrTerminal }

/// <summary>
/// Ядро интервью на чистом Npgsql, каждая публичная операция — одна транзакция.
/// НЕ компилировалась (нет NuGet). Последовательности SQL проверены tools/interview_verify.py.
/// </summary>
public class InterviewService(NpgsqlDataSource db)
{
    public async Task<CreateResult> CreateAsync(CreateInterviewRequest r, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        if (r.UserId is { } userId)
        {
            int monthlyLimit;
            await using (var plan = new NpgsqlCommand("""
                SELECT p.monthly_interview_limit FROM user_subscription s
                JOIN subscription_plan p ON p.id=s.plan_id
                WHERE s.user_id=@user AND p.is_active FOR UPDATE OF s
                """, conn, tx))
            {
                plan.Parameters.AddWithValue("user", userId);
                var value = await plan.ExecuteScalarAsync(ct);
                if (value is null) throw new ConflictException("Для аккаунта не выбран тарифный план.");
                monthlyLimit = (int)value;
            }

            await using (var existing = Cmd(conn, tx, InterviewSql.FindByRequest))
            {
                existing.Parameters.AddWithValue("profileId", r.ProfileId);
                existing.Parameters.AddWithValue("clientRequestId", r.ClientRequestId);
                if (await existing.ExecuteScalarAsync(ct) is Guid existingId)
                {
                    await tx.CommitAsync(ct);
                    return new CreateResult(existingId, false);
                }
            }

            var periodStart = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
            await using (var ensureUsage = new NpgsqlCommand("""
                INSERT INTO subscription_usage(user_id,period_start,interviews_started)
                VALUES(@user,@period,0) ON CONFLICT(user_id,period_start) DO NOTHING
                """, conn, tx))
            {
                ensureUsage.Parameters.AddWithValue("user", userId);
                ensureUsage.Parameters.AddWithValue("period", periodStart);
                await ensureUsage.ExecuteNonQueryAsync(ct);
            }
            await using (var reserve = new NpgsqlCommand("""
                UPDATE subscription_usage SET interviews_started=interviews_started+1
                WHERE user_id=@user AND period_start=@period AND interviews_started < @limit
                RETURNING interviews_started
                """, conn, tx))
            {
                reserve.Parameters.AddWithValue("user", userId);
                reserve.Parameters.AddWithValue("period", periodStart);
                reserve.Parameters.AddWithValue("limit", monthlyLimit);
                if (await reserve.ExecuteScalarAsync(ct) is null)
                    throw new SubscriptionLimitException("Лимит интервью по тарифу на этот месяц исчерпан.");
            }
        }

        var fit = CoveragePlanner.FitToBudget(r.Goals, r.MaxTurns, r.ReserveTurns);
        var config = System.Text.Json.Nodes.JsonNode.Parse(r.ConfigJson)!.AsObject();
        config["coverage_partial"] = fit.Partial;

        Guid? id;
        await using (var c = Cmd(conn, tx, InterviewSql.Insert))
        {
            c.Parameters.AddWithValue("profileId", r.ProfileId);
            c.Parameters.AddWithValue("clientRequestId", r.ClientRequestId);
            c.Parameters.AddWithValue("profileSnapshot", r.ProfileSnapshotJson);
            c.Parameters.AddWithValue("configSnapshot", config.ToJsonString());
            c.Parameters.AddWithValue("userId", (object?)r.UserId ?? DBNull.Value);
            id = (Guid?)await c.ExecuteScalarAsync(ct);
        }
        if (id is null) // идемпотентность: повтор того же запроса возвращает существующее интервью
        {
            await using var f = Cmd(conn, tx, InterviewSql.FindByRequest);
            f.Parameters.AddWithValue("profileId", r.ProfileId);
            f.Parameters.AddWithValue("clientRequestId", r.ClientRequestId);
            var existing = (Guid)(await f.ExecuteScalarAsync(ct))!;
            await tx.CommitAsync(ct);
            return new CreateResult(existing, false);
        }

        foreach (var g in r.Goals)
        {
            await using var c = Cmd(conn, tx, InterviewSql.InsertCoverage);
            c.Parameters.AddWithValue("interviewId", id.Value);
            c.Parameters.AddWithValue("criterionId", g.CriterionId);
            c.Parameters.AddWithValue("versionId", g.CriterionVersionId);
            c.Parameters.AddWithValue("required", fit.Goals.Any(f => f.CriterionId == g.CriterionId));
            await c.ExecuteNonQueryAsync(ct);
        }

        var turnId = await InsertGeneratingTurnAsync(conn, tx, id.Value, ct);
        await EnqueueAsync(conn, tx, "generate_turn", id.Value, $$"""{"turnId":"{{turnId}}"}""", $"generate_turn:{turnId}", r.GenerateTurnMaxAttempts, ct);
        await EventAsync(conn, tx, id.Value, "interview.created", "{}", ct);
        await tx.CommitAsync(ct);
        return new CreateResult(id.Value, true);
    }

    public async Task<AcceptResult> AcceptAnswerAsync(Guid interviewId, Guid turnId, Guid clientMessageId, string text,
        int routeMaxAttempts, int evaluateMaxAttempts, CancellationToken ct = default)
    {
        var normalized = TextNormalizer.Normalize(text);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var (status, _) = await LockAsync(conn, tx, interviewId, ct);               // 1. interview

        await using (var f = Cmd(conn, tx, InterviewSql.FindAnswer))               // повторная проверка ПОСЛЕ блокировки
        {
            f.Parameters.AddWithValue("interviewId", interviewId);
            f.Parameters.AddWithValue("clientMessageId", clientMessageId);
            await using var rd = await f.ExecuteReaderAsync(ct);
            if (await rd.ReadAsync(ct))
            {
                var sameTurn = rd.GetGuid(1) == turnId;
                var sameText = rd.GetString(2) == normalized;
                var existingId = rd.GetGuid(0);
                await rd.CloseAsync();
                if (!sameTurn || !sameText) throw new ConflictException("clientMessageId уже использован с другими данными");
                await tx.CommitAsync(ct);
                return new AcceptResult(existingId, true);
            }
        }

        if (status != "active") throw new ConflictException("Интервью не принимает ответы");

        string? turnStatus;
        await using (var l = Cmd(conn, tx, InterviewSql.LockTurn))                  // 2. turn
        {
            l.Parameters.AddWithValue("turnId", turnId);
            l.Parameters.AddWithValue("interviewId", interviewId);
            turnStatus = (string?)await l.ExecuteScalarAsync(ct);
        }
        if (turnStatus != "awaiting_answer") throw new ConflictException("Ход не ожидает ответа");

        Guid answerId;
        await using (var a = Cmd(conn, tx, InterviewSql.InsertAnswer))
        {
            a.Parameters.AddWithValue("interviewId", interviewId);
            a.Parameters.AddWithValue("turnId", turnId);
            a.Parameters.AddWithValue("clientMessageId", clientMessageId);
            a.Parameters.AddWithValue("text", text);
            a.Parameters.AddWithValue("textNormalized", normalized);
            answerId = (Guid)(await a.ExecuteScalarAsync(ct))!;
        }
        await using (var u = Cmd(conn, tx, InterviewSql.TurnToRouting))
        {
            u.Parameters.AddWithValue("turnId", turnId);
            if (await u.ExecuteNonQueryAsync(ct) != 1) throw new ConflictException("Ход не ожидает ответа");
        }

        await EnqueueAsync(conn, tx, "route_answer", interviewId, $$"""{"answerId":"{{answerId}}"}""", $"route_answer:{answerId}", routeMaxAttempts, ct);
        await EnqueueAsync(conn, tx, "evaluate_answer", interviewId, $$"""{"answerId":"{{answerId}}"}""", $"evaluate:{answerId}", evaluateMaxAttempts, ct); // P10
        await TouchAsync(conn, tx, interviewId, ct);
        await EventAsync(conn, tx, interviewId, "answer.accepted", $$"""{"answerId":"{{answerId}}"}""", ct);
        await tx.CommitAsync(ct);
        return new AcceptResult(answerId, false);
    }

    /// <summary>POST /finish: пользователь завершает интервью досрочно.</summary>
    public async Task<FinishOutcome> FinishAsync(Guid interviewId, int deadlineMinutes, int finalizeMaxAttempts, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var outcome = await EnterFinishingAsync(conn, tx, interviewId, "user_requested", deadlineMinutes, finalizeMaxAttempts, ct);
        await tx.CommitAsync(ct);
        return outcome;
    }

    /// <summary>
    /// enterFinishing (§7.5, P4, P5). Функция ВНУТРИ транзакции вызывающего: своих транзакций не открывает,
    /// InterviewLock берёт повторно (идемпотентно).
    /// </summary>
    public async Task<FinishOutcome> EnterFinishingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid interviewId,
        string reason, int deadlineMinutes, int finalizeMaxAttempts, CancellationToken ct = default)
    {
        var (status, _) = await LockAsync(conn, tx, interviewId, ct);
        if (status != "active") return FinishOutcome.AlreadyFinishingOrTerminal;     // безопасный no-op

        long answers;
        await using (var c = Cmd(conn, tx, InterviewSql.CountAnswers))
        {
            c.Parameters.AddWithValue("interviewId", interviewId);
            answers = (long)(await c.ExecuteScalarAsync(ct))!;
        }
        if (answers == 0)                                                           // P5
        {
            await Exec(conn, tx, InterviewSql.AbandonOpenTurns, ct, ("interviewId", interviewId));
            await Exec(conn, tx, InterviewSql.FailNoAnswers, ct, ("interviewId", interviewId));
            await EventAsync(conn, tx, interviewId, "interview.failed", """{"reason":"no_answers"}""", ct);
            return FinishOutcome.Failed;
        }

        await Exec(conn, tx, InterviewSql.SetFinishing, ct, ("interviewId", interviewId), ("reason", reason), ("deadlineMinutes", deadlineMinutes));
        await Exec(conn, tx, InterviewSql.AbandonOpenTurns, ct, ("interviewId", interviewId));
        await Exec(conn, tx, InterviewSql.SkipRouting, ct, ("interviewId", interviewId));
        await EnqueueAsync(conn, tx, "finalize_interview", interviewId, "{}", $"finalize_interview:{interviewId}", finalizeMaxAttempts, ct);
        await EventAsync(conn, tx, interviewId, "interview.finishing", $$"""{"reason":"{{reason}}"}""", ct);
        return FinishOutcome.Finishing;
    }

    // ── helpers ──
    private static NpgsqlCommand Cmd(NpgsqlConnection c, NpgsqlTransaction t, string sql) => new(sql, c, t);

    private static async Task Exec(NpgsqlConnection c, NpgsqlTransaction t, string sql, CancellationToken ct, params (string, object)[] ps)
    {
        await using var cmd = Cmd(c, t, sql);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<(string Status, string? FinishReason)> LockAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid id, CancellationToken ct)
    {
        await using var cmd = Cmd(c, t, InterviewSql.Lock);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Интервью {id} не найдено");
        return (r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1));
    }

    private static async Task<Guid> InsertGeneratingTurnAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid interviewId, CancellationToken ct)
    {
        await using var s = Cmd(c, t, InterviewSql.NextTurnSeq);
        s.Parameters.AddWithValue("interviewId", interviewId);
        var seq = (int)(await s.ExecuteScalarAsync(ct))!;
        await using var i = Cmd(c, t, InterviewSql.InsertTurn);
        i.Parameters.AddWithValue("interviewId", interviewId);
        i.Parameters.AddWithValue("seq", seq);
        return (Guid)(await i.ExecuteScalarAsync(ct))!;
    }

    private static Task EventAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid id, string type, string payload, CancellationToken ct)
        => Exec(c, t, InterviewSql.AppendEvent, ct, ("interviewId", id), ("type", type), ("payload", payload));

    private static Task TouchAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid id, CancellationToken ct)
        => Exec(c, t, InterviewSql.Touch, ct, ("interviewId", id));

    private static async Task EnqueueAsync(NpgsqlConnection c, NpgsqlTransaction t, string type, Guid interviewId, string payload,
        string dedupe, int maxAttempts, CancellationToken ct)
    {
        await using var cmd = Cmd(c, t, JobQueueSql.Enqueue);
        cmd.Parameters.AddWithValue("jobType", type);
        cmd.Parameters.AddWithValue("interviewId", interviewId);
        cmd.Parameters.AddWithValue("payload", payload);
        cmd.Parameters.AddWithValue("dedupeKey", dedupe);
        cmd.Parameters.AddWithValue("maxAttempts", maxAttempts);
        cmd.Parameters.Add(new NpgsqlParameter("runAfter", NpgsqlDbType.TimestampTz) { Value = DBNull.Value });
        await cmd.ExecuteScalarAsync(ct);   // повторная постановка с тем же ключом — no-op
    }
}
