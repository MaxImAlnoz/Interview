namespace InterviewForge.Infrastructure.Interviews;

/// <summary>
/// SQL ядра интервью (ТЗ v1.2 §3–7 + патч v1.3 P4, P5, P8). Порядок блокировок: interview → turn/answer → job → кэш.
/// Сценарии проверены на живом PostgreSQL 16 (tools/interview_verify.py).
/// </summary>
public static class InterviewSql
{
    public const string FindByRequest = "SELECT id FROM interview WHERE profile_id = @profileId AND client_request_id = @clientRequestId";

    public const string Insert = """
        INSERT INTO interview (profile_id, client_request_id, owner_user_id, profile_snapshot, config_snapshot)
        VALUES (@profileId, @clientRequestId, @userId, @profileSnapshot::jsonb, @configSnapshot::jsonb)
        ON CONFLICT (profile_id, client_request_id) DO NOTHING
        RETURNING id
        """;

    /// <summary>Единый InterviewLock: блокировка строки interview. Возвращает status, finish_reason.</summary>
    public const string Lock = "SELECT status, finish_reason FROM interview WHERE id = @id FOR UPDATE";

    public const string InsertCoverage = """
        INSERT INTO interview_criterion_coverage (interview_id, criterion_id, criterion_version_id, required)
        VALUES (@interviewId, @criterionId, @versionId, @required)
        """;

    public const string NextTurnSeq = "SELECT COALESCE(MAX(seq), 0) + 1 FROM turn WHERE interview_id = @interviewId";

    public const string InsertTurn = """
        INSERT INTO turn (interview_id, seq, status) VALUES (@interviewId, @seq, 'generating') RETURNING id
        """;

    /// <summary>Событие с монотонным seq через interview.last_event_seq (вызывать под InterviewLock).</summary>
    public const string AppendEvent = """
        WITH s AS (
            UPDATE interview SET last_event_seq = last_event_seq + 1 WHERE id = @interviewId RETURNING last_event_seq
        ), inserted AS (
            INSERT INTO interview_event (interview_id, seq, type, payload)
            SELECT @interviewId, last_event_seq, @type, @payload::jsonb FROM s
            RETURNING interview_id
        )
        SELECT pg_notify('interview_events', interview_id::text) FROM inserted
        """;

    public const string Touch = "UPDATE interview SET last_activity_at = now() WHERE id = @interviewId";

    // ── приём ответа ──
    public const string FindAnswer = """
        SELECT id, turn_id, text_normalized FROM answer
        WHERE interview_id = @interviewId AND client_message_id = @clientMessageId
        """;

    public const string LockTurn = "SELECT status FROM turn WHERE id = @turnId AND interview_id = @interviewId FOR UPDATE";

    public const string InsertAnswer = """
        INSERT INTO answer (interview_id, turn_id, client_message_id, text, text_normalized)
        VALUES (@interviewId, @turnId, @clientMessageId, @text, @textNormalized) RETURNING id
        """;

    /// <summary>0 строк = ход уже не ожидает ответа.</summary>
    public const string TurnToRouting = "UPDATE turn SET status = 'routing' WHERE id = @turnId AND status = 'awaiting_answer'";

    // ── enterFinishing (§7.5, P4, P5) ──
    public const string CountAnswers = "SELECT count(*) FROM answer WHERE interview_id = @interviewId";

    /// <summary>P5: принятых ответов 0 → сразу failed (no_answers), отчёт не создаётся.</summary>
    public const string FailNoAnswers = """
        UPDATE interview SET status = 'failed', failure_reason = 'no_answers' WHERE id = @interviewId AND status = 'active'
        """;

    public const string SetFinishing = """
        UPDATE interview SET status = 'finishing', finish_reason = @reason, finishing_since = now(),
               finalize_deadline_at = now() + make_interval(mins => @deadlineMinutes)
        WHERE id = @interviewId AND status = 'active'
        """;

    /// <summary>Шаг 8: ходы без принятого ответа → abandoned (routing → abandoned запрещён, такие ходы не затрагиваются).</summary>
    public const string AbandonOpenTurns = """
        UPDATE turn t SET status = 'abandoned'
        WHERE t.interview_id = @interviewId AND t.status IN ('generating', 'awaiting_answer')
          AND NOT EXISTS (SELECT 1 FROM answer a WHERE a.turn_id = t.id)
        """;

    /// <summary>Шаг 9 (P4): ход с принятым ответом и не completed → completed + routing_skipped одновременно.</summary>
    public const string SkipRouting = """
        UPDATE turn SET status = 'completed', routing_skipped = true
        WHERE interview_id = @interviewId AND status = 'routing'
        """;
}
