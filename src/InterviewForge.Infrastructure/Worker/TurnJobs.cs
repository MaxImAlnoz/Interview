using System.Text.Json;
using InterviewForge.Application.Ai;
using InterviewForge.Infrastructure.Ai;
using InterviewForge.Infrastructure.Interviews;
using InterviewForge.Infrastructure.Queue;
using Npgsql;
using NpgsqlTypes;

namespace InterviewForge.Infrastructure.Worker;

/// <summary>Параметры заданий (config/appsettings.interviewforge.json → InterviewForge:Jobs / Interview).</summary>
public record WorkerOptions(int FinalizeDeadlineMinutes = 15, int FinalizeMaxAttempts = 5, int GenerateTurnMaxAttempts = 5,
    int BuildReportMaxAttempts = 3, int FinalizeMaxRecoveryCycles = 3, int MinMeaningfulAnswers = 3, int MinCriteriaForCriticalCompetency = 2,
    string CalculationVersion = "v1");

/// <summary>
/// Контракт обработчика задания. Обработчик сам фиксирует итог задания в своей транзакции (fenced Succeed/Defer);
/// исключение = фактическая ошибка попытки (вызывающий цикл делает FailAsync); тихий возврат без Succeed = аренда потеряна, транзакция откатена.
/// </summary>
public interface IJobHandler
{
    string JobType { get; }
    Task HandleAsync(ClaimedJob job, CancellationToken ct);
    /// <summary>Dead-letter handler (§11.7): идемпотентен, всегда ставит handled_at.</summary>
    Task HandleDeadAsync(ClaimedJob job, CancellationToken ct);
}

/// <summary>Общие помощники транзакций Worker. НЕ компилировались с реальным Npgsql — проверка SQL: tools/worker_verify.py.</summary>
internal static class Tx
{
    public sealed record CoverageState(Guid CriterionId, bool Required, bool RoutingCovered, bool? FinalCovered, int FollowupsUsed);

    public static NpgsqlCommand Cmd(NpgsqlConnection c, NpgsqlTransaction t, string sql, params (string Name, object? Value)[] ps)
    {
        var cmd = new NpgsqlCommand(sql, c, t);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    public static async Task<int> ExecAsync(NpgsqlConnection c, NpgsqlTransaction t, string sql, CancellationToken ct, params (string, object?)[] ps)
    {
        await using var cmd = Cmd(c, t, sql, ps);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Fenced-обновление задания внутри транзакции вызывающего. false = аренда потеряна → вызывающий откатывает транзакцию.</summary>
    public static async Task<bool> FencedAsync(NpgsqlConnection c, NpgsqlTransaction t, string sql, ClaimedJob job, string worker,
        CancellationToken ct, params (string, object?)[] extra)
    {
        await using var cmd = Cmd(c, t, sql, ("id", job.Id), ("worker", worker), ("leaseToken", job.LeaseToken));
        foreach (var (n, v) in extra) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public static async Task<bool> LeaseValidAsync(NpgsqlConnection c, NpgsqlTransaction t, ClaimedJob job, string worker, CancellationToken ct)
    {
        await using var cmd = Cmd(c, t, TurnJobsSql.LeaseValid, ("id", job.Id), ("worker", worker), ("leaseToken", job.LeaseToken));
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>InterviewLock (первый в порядке блокировок). Возвращает status и конфиг.</summary>
    public static async Task<(string Status, int MaxTurns, int MaxFollowups)> LockInterviewAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid id, CancellationToken ct)
    {
        await using var cmd = Cmd(c, t, TurnJobsSql.LockInterviewCfg, ("id", id));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Интервью {id} не найдено");
        return (r.GetString(0), r.GetInt32(1), r.GetInt32(2));
    }

    public static async Task<(string Status, bool RoutingSkipped, Guid? CriterionId)?> LockTurnAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid turnId, Guid interviewId, CancellationToken ct)
    {
        await using var cmd = Cmd(c, t, TurnJobsSql.LockTurnFull, ("turnId", turnId), ("interviewId", interviewId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return (r.GetString(0), r.GetBoolean(1), r.IsDBNull(2) ? null : r.GetGuid(2));
    }

    public static async Task<List<CandidateView>> CandidatesAsync(NpgsqlConnection c, NpgsqlTransaction? t, Guid interviewId, int maxFollowups, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(TurnJobsSql.Candidates, c, t);
        cmd.Parameters.AddWithValue("interviewId", interviewId);
        cmd.Parameters.AddWithValue("maxFollowups", maxFollowups);
        var list = new List<CandidateView>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new CandidateView(r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), r.GetDecimal(4), r.GetBoolean(5),
                r.IsDBNull(6) ? null : r.GetString(6), r.GetInt32(7)));
        return list;
    }

    public static async Task<List<CoverageState>> CoverageSnapshotAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid interviewId, CancellationToken ct)
    {
        await using var cmd = Cmd(c, t, TurnJobsSql.CoverageSnapshot, ("interviewId", interviewId));
        var states = new List<CoverageState>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            states.Add(new CoverageState(r.GetGuid(0), r.GetBoolean(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetBoolean(3), r.GetInt32(4)));
        return states;
    }

    public static Task EventAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid interviewId, string type, string payload, CancellationToken ct)
        => ExecAsync(c, t, InterviewSql.AppendEvent, ct, ("interviewId", interviewId), ("type", type), ("payload", payload));

    public static Guid ReadGuid(string payload, string name)
    {
        using var doc = JsonDocument.Parse(payload);
        return Guid.Parse(doc.RootElement.GetProperty(name).GetString()!);
    }
}

public enum NextStep { Continued, Finishing, Failed }

/// <summary>
/// decideNextStep (патч P2 п.3, P1): вызывается внутри транзакции, после того как текущий ход переведён в completed.
/// Есть кандидаты и лимит не исчерпан → новый ход generating + generate_turn; иначе enterFinishing.
/// stoppedByRoutingFailure = true (dead-letter route_answer, P1): остановка идёт с причиной routing_failed.
/// </summary>
public static class DecideNext
{
    public static async Task<NextStep> RunAsync(NpgsqlConnection conn, NpgsqlTransaction tx, InterviewService interviews, WorkerOptions o,
        Guid interviewId, int maxTurns, int maxFollowups, bool stoppedByRoutingFailure, CancellationToken ct)
    {
        var candidates = await Tx.CandidatesAsync(conn, tx, interviewId, maxFollowups, ct);
        long turns;
        await using (var c = Tx.Cmd(conn, tx, TurnJobsSql.CountTurns, ("interviewId", interviewId)))
            turns = (long)(await c.ExecuteScalarAsync(ct))!;

        string? stopReason = null;
        if (candidates.Count == 0) stopReason = stoppedByRoutingFailure ? "routing_failed" : "coverage_reached";
        else if (turns >= maxTurns) stopReason = stoppedByRoutingFailure ? "routing_failed" : "max_turns";

        if (stopReason is not null)
        {
            var outcome = await interviews.EnterFinishingAsync(conn, tx, interviewId, stopReason, o.FinalizeDeadlineMinutes, o.FinalizeMaxAttempts, ct);
            return outcome == FinishOutcome.Failed ? NextStep.Failed : NextStep.Finishing;
        }

        int seq;
        await using (var s = Tx.Cmd(conn, tx, InterviewSql.NextTurnSeq, ("interviewId", interviewId)))
            seq = (int)(await s.ExecuteScalarAsync(ct))!;
        Guid turnId;
        await using (var i = Tx.Cmd(conn, tx, InterviewSql.InsertTurn, ("interviewId", interviewId), ("seq", seq)))
            turnId = (Guid)(await i.ExecuteScalarAsync(ct))!;

        await using (var e = new NpgsqlCommand(JobQueueSql.Enqueue, conn, tx))
        {
            e.Parameters.AddWithValue("jobType", "generate_turn");
            e.Parameters.Add(new NpgsqlParameter("interviewId", NpgsqlDbType.Uuid) { Value = interviewId });
            e.Parameters.AddWithValue("payload", $$"""{"turnId":"{{turnId}}"}""");
            e.Parameters.AddWithValue("dedupeKey", $"generate_turn:{turnId}");
            e.Parameters.AddWithValue("maxAttempts", o.GenerateTurnMaxAttempts);
            e.Parameters.Add(new NpgsqlParameter("runAfter", NpgsqlDbType.TimestampTz) { Value = DBNull.Value });
            await e.ExecuteScalarAsync(ct);
        }
        await Tx.EventAsync(conn, tx, interviewId, "turn.started", $$"""{"turnId":"{{turnId}}","seq":{{seq}}}""", ct);
        return NextStep.Continued;
    }
}

/// <summary>generate_turn (§4.2, P9): 3 транзакции — проверка → AI вне транзакции → применение.</summary>
public class GenerateTurnHandler(NpgsqlDataSource db, IInterviewProvider ai, InterviewService interviews, WorkerOptions options, string workerId) : IJobHandler
{
    public string JobType => "generate_turn";

    public async Task HandleAsync(ClaimedJob job, CancellationToken ct)
    {
        var interviewId = job.InterviewId ?? throw new InvalidOperationException("generate_turn без interview_id");
        var turnId = Tx.ReadGuid(job.Payload, "turnId");

        // ── tx 1: короткая проверка без блокировок ──
        string interviewStatus, turnStatus, profileSnapshot; int maxFollowups;
        await using (var cmd = db.CreateCommand(TurnJobsSql.ReadForGenerate))
        {
            cmd.Parameters.AddWithValue("turnId", turnId);
            cmd.Parameters.AddWithValue("interviewId", interviewId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Ход {turnId} не найден");
            interviewStatus = r.GetString(0); turnStatus = r.GetString(1); maxFollowups = r.GetInt32(2); profileSnapshot = r.GetString(3);
        }
        if (interviewStatus != "active" || turnStatus != "generating") { await FinishNoOpAsync(job, ct); return; }

        // lease_token starts at 1. A later claim means the previous generation attempt
        // lost its lease (for example after a Worker restart), so tell SSE clients to
        // discard any transient output from that attempt. A page reconnect never claims
        // the job and therefore never emits this event.
        if (job.IsRetry)
            await PublishRestartedAsync(job, interviewId, turnId, ct);

        List<CandidateView> offered;
        await using (var conn = await db.OpenConnectionAsync(ct))
            offered = await Tx.CandidatesAsync(conn, null, interviewId, maxFollowups, ct);

        if (offered.Count == 0)   // допустимых шагов нет: ход без вопроса не нужен → завершение по покрытию
        {
            await StopWithoutCandidatesAsync(job, interviewId, turnId, ct);
            return;
        }

        // ── AI-вызов вне транзакции ──
        var request = new QuestionRequest(interviewId, turnId, profileSnapshot, offered) { JobId = job.Id };
        var rejectedSelections = new List<string>();
        CandidateView chosen;
        string questionText;
        string questionSource;
        try
        {
            var result = await ai.GenerateQuestionAsync(request, ct);
            chosen = Validate(result, offered);
            questionText = result.QuestionText.Trim();
            questionSource = "ai";
        }
        catch (InvalidAiResponseException)
        {
            // §5.4: retry once for malformed output or a selection outside the offered set.
            rejectedSelections.Add("invalid_ai_selection");
            try
            {
                var retry = await ai.GenerateQuestionAsync(request, ct);
                chosen = Validate(retry, offered);
                questionText = retry.QuestionText.Trim();
                questionSource = "ai";
            }
            catch (InvalidAiResponseException)
            {
                rejectedSelections.Add("invalid_ai_selection_after_retry");
                chosen = offered[0];
                questionText = DeterministicFallback(chosen, profileSnapshot);
                questionSource = "fallback";
            }
        }

        // ── tx 3: применение ──
        await using var conn3 = await db.OpenConnectionAsync(ct);
        await using var tx = await conn3.BeginTransactionAsync(ct);
        var (status, _, maxF) = await Tx.LockInterviewAsync(conn3, tx, interviewId, ct);          // 1. interview
        var turn = await Tx.LockTurnAsync(conn3, tx, turnId, interviewId, ct);                    // 2. turn
        if (status != "active" || turn is null || turn.Value.Status != "generating")
        {
            await SucceedOrRollbackAsync(conn3, tx, job, ct);                                     // ход неактуален → результат не применяется
            return;
        }
        if (!await Tx.LeaseValidAsync(conn3, tx, job, workerId, ct)) { await tx.RollbackAsync(ct); return; }

        var nowOffered = await Tx.CandidatesAsync(conn3, tx, interviewId, maxF, ct);              // P9: повторная проверка допустимости
        if (!nowOffered.Any(c => c.CriterionId == chosen.CriterionId && c.Action == chosen.Action))
        {
            // выбор устарел: не применять, перегенерировать без роста attempts (defer, не ошибка)
            if (await Tx.FencedAsync(conn3, tx, JobQueueSql.Defer, job, workerId, ct, ("delaySeconds", 0.0))) await tx.CommitAsync(ct);
            else await tx.RollbackAsync(ct);
            return;
        }

        await ApplyAsync(conn3, tx, interviewId, turnId, chosen.CriterionId, chosen.Action, questionText, questionSource, nowOffered, ct,
            rejectedSelections, rejectedSelections.Count == 0 ? null : "invalid_ai_response");
        await SucceedOrRollbackAsync(conn3, tx, job, ct);
    }

    /// <summary>Dead-letter generate_turn (§12.1, §4.3, патч «Мелочи»): fallback → вопрос в существующий ход; иначе turn failed + enterFinishing(generation_failed).</summary>
    public async Task HandleDeadAsync(ClaimedJob job, CancellationToken ct)
    {
        var interviewId = job.InterviewId ?? throw new InvalidOperationException("generate_turn без interview_id");
        var turnId = Tx.ReadGuid(job.Payload, "turnId");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (status, _, maxF) = await Tx.LockInterviewAsync(conn, tx, interviewId, ct);
        var turn = await Tx.LockTurnAsync(conn, tx, turnId, interviewId, ct);

        if (status == "active" && turn is not null && turn.Value.Status == "generating")
        {
            var offered = await Tx.CandidatesAsync(conn, tx, interviewId, maxF, ct);
            string profileSnapshot;
            await using (var snapshot = Tx.Cmd(conn, tx, "SELECT profile_snapshot::text FROM interview WHERE id=@id", ("id", interviewId)))
                profileSnapshot = (string)(await snapshot.ExecuteScalarAsync(ct))!;
            var fallback = offered.FirstOrDefault();
            if (fallback is not null)
                await ApplyAsync(conn, tx, interviewId, turnId, fallback.CriterionId, fallback.Action,
                    DeterministicFallback(fallback, profileSnapshot), "fallback", offered, ct);
            else
            {
                await Tx.ExecAsync(conn, tx, TurnJobsSql.FailTurn, ct, ("turnId", turnId));        // failed, не abandoned
                await Tx.EventAsync(conn, tx, interviewId, "turn.failed", $$"""{"turnId":"{{turnId}}"}""", ct);
                await interviews.EnterFinishingAsync(conn, tx, interviewId, "generation_failed", options.FinalizeDeadlineMinutes, options.FinalizeMaxAttempts, ct);
            }
        }
        await Tx.ExecAsync(conn, tx, JobQueueSql.MarkHandled, ct, ("id", job.Id));                  // всегда, в т.ч. при no-op
        await tx.CommitAsync(ct);
    }

    private static CandidateView Validate(QuestionResult r, IReadOnlyList<CandidateView> offered)
    {
        if (string.IsNullOrWhiteSpace(r.QuestionText) || r.QuestionText.Length > 4000)
            throw new InvalidAiResponseException("Пустой или слишком длинный вопрос");
        return offered.FirstOrDefault(c => c.CriterionId == r.CriterionId && c.Action == r.Action)
               ?? throw new InvalidAiResponseException("Критерий/действие вне выданного набора кандидатов");
    }

    private static string DeterministicFallback(CandidateView candidate, string profileSnapshot)
    {
        var language = "ru";
        try
        {
            using var document = JsonDocument.Parse(profileSnapshot);
            if (document.RootElement.TryGetProperty("interviewLanguage", out var value) && value.GetString() == "en") language = "en";
        }
        catch (JsonException) { }
        var fallback = candidate.FallbackQuestion?.Trim();
        var fallbackCyrillic = fallback?.Count(c => c is >= '\u0400' and <= '\u04ff') ?? 0;
        var fallbackLatin = fallback?.Count(char.IsAsciiLetter) ?? 0;
        if (!string.IsNullOrWhiteSpace(fallback) && !QuestionTextGuard.HasUnavailableVisualReference(fallback) &&
            (language == "ru" ? fallbackCyrillic > 0 && fallbackLatin <= fallbackCyrillic * 2 : fallbackLatin > fallbackCyrillic * 2))
            return fallback!;
        return language == "en"
            ? "Describe a concrete example from a project. What decision did you make, and how did you verify the result?"
            : "Приведите конкретный пример из проекта. Какое решение вы приняли и чем подтвердили результат?";
    }

    private async Task ApplyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid interviewId, Guid turnId, Guid criterionId, string action,
        string question, string source, IReadOnlyList<CandidateView> offered, CancellationToken ct,
        IReadOnlyList<string>? rejectedSelections = null, string? transitionReason = null)
    {
        var selected = offered.FirstOrDefault(c => c.CriterionId == criterionId && c.Action == action);
        var coverageBefore = await Tx.CoverageSnapshotAsync(conn, tx, interviewId, ct);
        var snapshot = JsonSerializer.Serialize(new
        {
            stage = selected?.PlanningStage,
            candidates = offered.Select(c => new { c.CriterionId, c.Action, c.VersionId, c.IsCritical, c.Weight, c.PlanningStage }),
            selected = new { criterionId, action },
            rejectedSelections = rejectedSelections ?? Array.Empty<string>(),
            seed = (long?)null,
            transitionReason = transitionReason ?? (selected is not null && selected.PlanningStage > 0 ? "no_candidates_in_earlier_stages" : null),
            coverageBefore = coverageBefore.Select(c => new { criterionId = c.CriterionId, c.Required, routingCovered = c.RoutingCovered,
                finalCovered = c.FinalCovered, followupsUsed = c.FollowupsUsed })
        });
        var n = await Tx.ExecAsync(conn, tx, TurnJobsSql.ApplyQuestion, ct, ("turnId", turnId), ("criterionId", criterionId), ("action", action),
            ("question", question), ("source", source), ("snapshot", snapshot));
        if (n != 1) throw new InvalidOperationException("Ход уже не generating");
        if (selected is null) throw new InvalidOperationException("Выбранный критерий отсутствует в снимке кандидатов");
        await Tx.ExecAsync(conn, tx, TurnJobsSql.InsertTurnCriterion, ct,
            ("turnId", turnId), ("criterionId", criterionId), ("versionId", selected.VersionId));
        if (action == "follow_up")
            await Tx.ExecAsync(conn, tx, TurnJobsSql.BumpFollowup, ct, ("interviewId", interviewId), ("criterionId", criterionId));
        var payload = $$"""{"turnId":"{{turnId}}"}""";
        await Tx.EventAsync(conn, tx, interviewId, "message.completed", payload, ct);
        await Tx.EventAsync(conn, tx, interviewId, "turn.awaiting_answer", payload, ct);
    }

    private async Task StopWithoutCandidatesAsync(ClaimedJob job, Guid interviewId, Guid turnId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (status, _, _) = await Tx.LockInterviewAsync(conn, tx, interviewId, ct);
        var turn = await Tx.LockTurnAsync(conn, tx, turnId, interviewId, ct);
        if (status == "active" && turn is { Status: "generating" })
            await interviews.EnterFinishingAsync(conn, tx, interviewId, "coverage_reached", options.FinalizeDeadlineMinutes, options.FinalizeMaxAttempts, ct);  // шаг 8 переведёт пустой ход в abandoned
        await SucceedOrRollbackAsync(conn, tx, job, ct);
    }

    private async Task SucceedOrRollbackAsync(NpgsqlConnection conn, NpgsqlTransaction tx, ClaimedJob job, CancellationToken ct)
    {
        if (await Tx.FencedAsync(conn, tx, JobQueueSql.Succeed, job, workerId, ct)) await tx.CommitAsync(ct);
        else await tx.RollbackAsync(ct);       // аренда потеряна: результат откатывается (§11.5)
    }

    private async Task PublishRestartedAsync(ClaimedJob job, Guid interviewId, Guid turnId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (status, _, _) = await Tx.LockInterviewAsync(conn, tx, interviewId, ct);
        var turn = await Tx.LockTurnAsync(conn, tx, turnId, interviewId, ct);
        if (status == "active" && turn is { Status: "generating" } &&
            await Tx.LeaseValidAsync(conn, tx, job, workerId, ct))
        {
            await Tx.EventAsync(conn, tx, interviewId, "turn.restarted",
                JsonSerializer.Serialize(new { turnId, attempt = job.LeaseToken }), ct);
        }
        await tx.CommitAsync(ct);
    }

    private async Task FinishNoOpAsync(ClaimedJob job, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SucceedOrRollbackAsync(conn, tx, job, ct);
    }
}

/// <summary>route_answer (§7.8, патч P2) и его dead-letter (P1).</summary>
public class RouteAnswerHandler(NpgsqlDataSource db, IInterviewProvider ai, InterviewService interviews, WorkerOptions options, string workerId) : IJobHandler
{
    public string JobType => "route_answer";

    public async Task HandleAsync(ClaimedJob job, CancellationToken ct)
    {
        var interviewId = job.InterviewId ?? throw new InvalidOperationException("route_answer без interview_id");
        var answerId = Tx.ReadGuid(job.Payload, "answerId");

        // ── tx 1: короткая проверка: active, ход routing, routing_skipped=false ──
        string interviewStatus, turnStatus, question, answerText; bool skipped; Guid turnId; Guid? criterionId;
        await using (var cmd = db.CreateCommand(TurnJobsSql.ReadForRoute))
        {
            cmd.Parameters.AddWithValue("answerId", answerId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Ответ {answerId} не найден");
            interviewStatus = r.GetString(0); turnId = r.GetGuid(1); turnStatus = r.GetString(2); skipped = r.GetBoolean(3);
            criterionId = r.IsDBNull(4) ? null : r.GetGuid(4); question = r.GetString(5); answerText = r.GetString(6);
        }
        if (interviewStatus != "active" || turnStatus != "routing" || skipped || criterionId is null) { await FinishNoOpAsync(job, ct); return; }

        string statement;
        await using (var cmd = db.CreateCommand(TurnJobsSql.CriterionStatement))
        {
            cmd.Parameters.AddWithValue("turnId", turnId);
            cmd.Parameters.AddWithValue("criterionId", criterionId.Value);
            statement = (string?)await cmd.ExecuteScalarAsync(ct) ?? throw new InvalidAiResponseException("Нет approved-версии критерия");
        }

        // ── AI-вызов вне транзакции; ответ пользователя — недоверенные данные (защита от prompt injection в системном промпте) ──
        var result = await ai.AssessRoutingAsync(new RoutingRequest(answerId, question, answerText, statement)
        { InterviewId = interviewId, JobId = job.Id }, ct);
        if (result is null) throw new InvalidAiResponseException("Пустой ответ RoutingAssessment");

        // ── tx 3 ──
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (status, maxTurns, maxFollowups) = await Tx.LockInterviewAsync(conn, tx, interviewId, ct);   // 1. interview
        var turn = await Tx.LockTurnAsync(conn, tx, turnId, interviewId, ct);                            // 2. turn
        if (status != "active" || turn is null || turn.Value.Status != "routing" || turn.Value.RoutingSkipped)
        {
            await SucceedOrRollbackAsync(conn, tx, job, ct);                                              // неактуально → no-op
            return;
        }
        if (!await Tx.LeaseValidAsync(conn, tx, job, workerId, ct)) { await tx.RollbackAsync(ct); return; }

        await Tx.ExecAsync(conn, tx, TurnJobsSql.SaveRouting, ct, ("answerId", answerId),
            ("result", JsonSerializer.Serialize(new { covered = result.Covered, reasoning = result.Reasoning })));
        await Tx.ExecAsync(conn, tx, TurnJobsSql.MarkRoutingCovered, ct, ("interviewId", interviewId), ("criterionId", criterionId.Value), ("covered", result.Covered));
        if (await Tx.ExecAsync(conn, tx, TurnJobsSql.CompleteRoutedTurn, ct, ("turnId", turnId), ("covered", result.Covered)) != 1)
            throw new InvalidOperationException("Ход не routing");                                        // «сначала completed у текущего хода»
        await Tx.ExecAsync(conn, tx, TurnJobsSql.UpdatePlanningCoverageAfter, ct, ("turnId", turnId), ("answerId", answerId));
        await DecideNext.RunAsync(conn, tx, interviews, options, interviewId, maxTurns, maxFollowups, false, ct);
        await SucceedOrRollbackAsync(conn, tx, job, ct);                                                  // job succeeded в той же tx
    }

    /// <summary>Dead-letter route_answer (P1): одна транзакция, ход completed с routing_covered=false, затем та же decideNextStep.</summary>
    public async Task HandleDeadAsync(ClaimedJob job, CancellationToken ct)
    {
        var interviewId = job.InterviewId ?? throw new InvalidOperationException("route_answer без interview_id");
        var answerId = Tx.ReadGuid(job.Payload, "answerId");
        Guid turnId;
        await using (var cmd = db.CreateCommand("SELECT turn_id FROM answer WHERE id = @answerId"))
        {
            cmd.Parameters.AddWithValue("answerId", answerId);
            turnId = (Guid)(await cmd.ExecuteScalarAsync(ct))!;   // turn_id ответа неизменяем — читать до блокировок безопасно
        }

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (status, maxTurns, maxFollowups) = await Tx.LockInterviewAsync(conn, tx, interviewId, ct);
        var turn = await Tx.LockTurnAsync(conn, tx, turnId, interviewId, ct);

        if (status == "active" && turn is { Status: "routing", RoutingSkipped: false })
        {
            await Tx.ExecAsync(conn, tx, TurnJobsSql.CompleteRoutedTurn, ct, ("turnId", turnId), ("covered", false));
            await Tx.ExecAsync(conn, tx, TurnJobsSql.UpdatePlanningCoverageAfter, ct, ("turnId", turnId), ("answerId", answerId));
            await DecideNext.RunAsync(conn, tx, interviews, options, interviewId, maxTurns, maxFollowups, true, ct);
        }
        await Tx.ExecAsync(conn, tx, JobQueueSql.MarkHandled, ct, ("id", job.Id));
        await tx.CommitAsync(ct);
    }

    private async Task SucceedOrRollbackAsync(NpgsqlConnection conn, NpgsqlTransaction tx, ClaimedJob job, CancellationToken ct)
    {
        if (await Tx.FencedAsync(conn, tx, JobQueueSql.Succeed, job, workerId, ct)) await tx.CommitAsync(ct);
        else await tx.RollbackAsync(ct);
    }

    private async Task FinishNoOpAsync(ClaimedJob job, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SucceedOrRollbackAsync(conn, tx, job, ct);
    }
}
