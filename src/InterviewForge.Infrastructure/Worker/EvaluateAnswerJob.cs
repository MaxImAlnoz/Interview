using System.Text.Json;
using InterviewForge.Application.Ai;
using InterviewForge.Domain.Rules;
using InterviewForge.Infrastructure.Queue;
using Npgsql;

namespace InterviewForge.Infrastructure.Worker;

/// <summary>
/// evaluate_answer (§6.2, §8, §10.4; патч P10): одно задание на ответ, оцениваются все критерии хода.
/// 3 шага: короткое чтение без блокировок → AI вне транзакции + валидация → одна транзакция
/// (lock interview → lease → сохранить результаты → проверить готовность → разбудить finalize → Succeed).
/// НЕ компилировалось с реальным Npgsql — SQL и сценарии проверены tools/evaluate_verify.py.
/// </summary>
public class EvaluateAnswerHandler(NpgsqlDataSource db, IEvaluationProvider ai, string workerId) : IJobHandler
{
    public string JobType => "evaluate_answer";

    public async Task HandleAsync(ClaimedJob job, CancellationToken ct)
    {
        var interviewId = job.InterviewId ?? throw new InvalidOperationException("evaluate_answer без interview_id");
        var answerId = Tx.ReadGuid(job.Payload, "answerId");

        // ── шаг 1: чтение без блокировок ──
        string interviewStatus, question, answerText, answerNormalized; Guid turnId;
        await using (var cmd = db.CreateCommand(EvaluationJobsSql.ReadForEvaluate))
        {
            cmd.Parameters.AddWithValue("answerId", answerId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Ответ {answerId} не найден");
            interviewStatus = r.GetString(0); turnId = r.GetGuid(1); question = r.GetString(2); answerText = r.GetString(3); answerNormalized = r.GetString(4);
        }
        if (interviewStatus == "failed") { await FinishNoOpAsync(job, ct); return; }     // P5: при failed висящие evaluate — no-op

        var criteria = new List<EvalCriterionView>();
        await using (var cmd = db.CreateCommand(EvaluationJobsSql.CriteriaForTurn))
        {
            cmd.Parameters.AddWithValue("turnId", turnId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                criteria.Add(new EvalCriterionView(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4)));
        }
        if (criteria.Count == 0) throw new InvalidOperationException($"У хода {turnId} нет критериев с approved-версией");

        // ── шаг 2: AI вне транзакции; ответ пользователя — недоверенные данные (защита от prompt injection в системном промпте) ──
        var output = await ai.EvaluateAsync(new EvaluationRequest(answerId, question, answerText, criteria)
        { InterviewId = interviewId, JobId = job.Id }, ct);
        if (output is null || string.IsNullOrWhiteSpace(output.PromptVersion)) throw new InvalidAiResponseException("Пустой ответ оценщика или нет prompt_version");

        ValidationOutcome outcome;
        try { outcome = EvaluationValidator.Validate(criteria.Select(c => c.CriterionId).ToList(), output.Results, answerNormalized); }
        catch (InvalidEvaluationException e)
        {
            await RecordErrorAsync(answerId, job, "invalid_ai_response", JsonSerializer.Serialize(new { message = e.Message }), ct);   // автономная запись: не откатится
            throw new InvalidAiResponseException(e.Message);                                                                          // фактическая ошибка попытки
        }

        // ── шаг 3: одна транзакция ──
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (status, _, _) = await Tx.LockInterviewAsync(conn, tx, interviewId, ct);               // 1. interview
        if (status == "failed") { await SucceedOrRollbackAsync(conn, tx, job, ct); return; }        // no-op
        if (!await Tx.LeaseValidAsync(conn, tx, job, workerId, ct)) { await tx.RollbackAsync(ct); return; }

        var late = status == "completed";                                                          // §8.8: диагностический результат, applied_at не ставится
        var versions = criteria.ToDictionary(c => c.CriterionId, c => c.VersionId);
        foreach (var r in outcome.Results)
            await Tx.ExecAsync(conn, tx, EvaluationJobsSql.InsertResult, ct,
                ("answerId", answerId), ("criterionId", r.CriterionId), ("versionId", versions[r.CriterionId]),
                ("coverageStatus", r.CoverageStatus), ("s", r.S), ("factualErrors", JsonSerializer.Serialize(r.FactualErrors.Select(e => new { severity = e.Severity, description = e.Description }))),
                ("fragments", JsonSerializer.Serialize(r.Fragments)), ("explanation", r.Explanation), ("promptVersion", output.PromptVersion), ("isLate", late));
        foreach (var d in outcome.Diagnostics)
            await Tx.ExecAsync(conn, tx, EvaluationJobsSql.InsertError, ct, ("answerId", answerId), ("jobId", job.Id), ("attempt", job.Attempts),
                ("code", d.Code), ("details", JsonSerializer.Serialize(new { criterionId = d.CriterionId, d.Details })));

        if (!late) await Tx.ExecAsync(conn, tx, TurnJobsSql.UpdatePlanningCoverageAfter, ct, ("turnId", turnId), ("answerId", answerId));
        if (status == "finishing") await WakeFinalizeIfReadyAsync(conn, tx, interviewId, ct);       // §10.4 п.3–4
        await SucceedOrRollbackAsync(conn, tx, job, ct);                                            // job succeeded в той же tx
    }

    /// <summary>Dead-letter evaluate_answer (§10.5, §12.3): оценка недоступна (не отрицательная); под блокировкой interview будим finalize, если остальные готовы.</summary>
    public async Task HandleDeadAsync(ClaimedJob job, CancellationToken ct)
    {
        var interviewId = job.InterviewId ?? throw new InvalidOperationException("evaluate_answer без interview_id");
        var answerId = Tx.ReadGuid(job.Payload, "answerId");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (status, _, _) = await Tx.LockInterviewAsync(conn, tx, interviewId, ct);                // 1. interview
        await Tx.ExecAsync(conn, tx, EvaluationJobsSql.InsertError, ct, ("answerId", answerId), ("jobId", job.Id), ("attempt", job.Attempts),
            ("code", "evaluate_dead"), ("details", "{}"));
        await Tx.ExecAsync(conn, tx, JobQueueSql.MarkHandled, ct, ("id", job.Id));                  // handled_at ДО проверки готовности: он входит в её условие
        if (status == "finishing") await WakeFinalizeIfReadyAsync(conn, tx, interviewId, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Вызывается под блокировкой interview. Все оценки готовы → finalize_interview.run_after = now().</summary>
    internal static async Task WakeFinalizeIfReadyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid interviewId, CancellationToken ct)
    {
        long notReady;
        await using (var c = Tx.Cmd(conn, tx, EvaluationJobsSql.CountNotReady, ("interviewId", interviewId)))
            notReady = (long)(await c.ExecuteScalarAsync(ct))!;
        if (notReady == 0)
            await Tx.ExecAsync(conn, tx, EvaluationJobsSql.WakeFinalize, ct, ("interviewId", interviewId));
    }

    private async Task RecordErrorAsync(Guid answerId, ClaimedJob job, string code, string detailsJson, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(EvaluationJobsSql.InsertError);
        cmd.Parameters.AddWithValue("answerId", answerId);
        cmd.Parameters.AddWithValue("jobId", job.Id);
        cmd.Parameters.AddWithValue("attempt", job.Attempts);
        cmd.Parameters.AddWithValue("code", code);
        cmd.Parameters.AddWithValue("details", detailsJson);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task SucceedOrRollbackAsync(NpgsqlConnection conn, NpgsqlTransaction tx, ClaimedJob job, CancellationToken ct)
    {
        if (await Tx.FencedAsync(conn, tx, JobQueueSql.Succeed, job, workerId, ct)) await tx.CommitAsync(ct);
        else await tx.RollbackAsync(ct);       // аренда потеряна: результат откатывается (§11.5)
    }

    private async Task FinishNoOpAsync(ClaimedJob job, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SucceedOrRollbackAsync(conn, tx, job, ct);
    }
}
