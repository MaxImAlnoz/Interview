namespace InterviewForge.Infrastructure.Queue;

/// <summary>
/// SQL очереди (ТЗ v1.2 §11, патч P3). Параметры — Npgsql-стиль (@name).
/// Все запросы проверены на живом PostgreSQL 16 (tools/queue_verify.py).
/// </summary>
public static class JobQueueSql
{
    /// <summary>
    /// Атомарный захват одного задания (pending с наступившим run_after либо running с просроченной арендой).
    /// Просроченный running: attempts+1 (P3); при attempts+1 >= max_attempts задание становится dead
    /// (в этом случае вызывающий НЕ выполняет задание, а запускает dead-letter handler).
    /// lease_token растёт при каждом захвате. Параметры: @worker, @leaseSeconds.
    /// </summary>
    public const string Claim = """
        WITH c AS (
            SELECT id FROM background_job
            WHERE (status = 'pending' AND run_after <= now())
               OR (status = 'running' AND locked_until < now())
            ORDER BY run_after, created_at
            LIMIT 1
            FOR UPDATE SKIP LOCKED
        )
        UPDATE background_job j SET
            attempts     = CASE WHEN j.status = 'running' THEN j.attempts + 1 ELSE j.attempts END,
            status       = CASE WHEN j.status = 'running' AND j.attempts + 1 >= j.max_attempts
                                THEN 'dead' ELSE 'running' END,
            locked_by    = CASE WHEN j.status = 'running' AND j.attempts + 1 >= j.max_attempts
                                THEN NULL ELSE @worker END,
            locked_until = CASE WHEN j.status = 'running' AND j.attempts + 1 >= j.max_attempts
                                THEN NULL ELSE now() + make_interval(secs => @leaseSeconds) END,
            lease_token  = j.lease_token + 1,
            last_error   = CASE WHEN j.status = 'running' THEN 'lease expired' ELSE j.last_error END,
            updated_at   = now()
        FROM c
        WHERE j.id = c.id
        RETURNING j.id, j.job_type, j.payload, j.status, j.attempts, j.max_attempts, j.lease_token, j.interview_id
        """;

    private const string Fence = """
        WHERE id = @id AND status = 'running' AND locked_by = @worker
          AND lease_token = @leaseToken AND locked_until > now()
        """;

    /// <summary>Продление аренды. 0 строк = аренда потеряна. @id, @worker, @leaseToken, @leaseSeconds.</summary>
    public const string Heartbeat = $"""
        UPDATE background_job SET locked_until = now() + make_interval(secs => @leaseSeconds), updated_at = now()
        {Fence}
        """;

    /// <summary>Успех. 0 строк = аренда потеряна, результат нужно откатить.</summary>
    public const string Succeed = $"""
        UPDATE background_job SET status = 'succeeded', locked_by = NULL, locked_until = NULL, updated_at = now()
        {Fence}
        """;

    /// <summary>
    /// Фактическая ошибка: attempts+1, last_error; при исчерпании — dead, иначе pending с задержкой @backoffSeconds
    /// (backoff и джиттер считает вызывающий). Возвращает итоговый status.
    /// </summary>
    public const string Fail = $"""
        UPDATE background_job SET
            attempts     = attempts + 1,
            status       = CASE WHEN attempts + 1 >= max_attempts THEN 'dead' ELSE 'pending' END,
            run_after    = CASE WHEN attempts + 1 >= max_attempts THEN run_after
                                ELSE now() + make_interval(secs => @backoffSeconds) END,
            last_error   = @error,
            locked_by    = NULL,
            locked_until = NULL,
            updated_at   = now()
        {Fence}
        RETURNING status
        """;

    /// <summary>Defer: не ошибка. attempts не меняется, растёт defer_count, задание возвращается в pending.</summary>
    public const string Defer = $"""
        UPDATE background_job SET
            defer_count  = defer_count + 1,
            status       = 'pending',
            run_after    = now() + make_interval(secs => @delaySeconds),
            locked_by    = NULL,
            locked_until = NULL,
            updated_at   = now()
        {Fence}
        """;

    /// <summary>Постановка с дедупликацией по dedupe_key. Пустой результат = задание уже существует.</summary>
    public const string Enqueue = """
        INSERT INTO background_job (job_type, interview_id, payload, dedupe_key, max_attempts, run_after)
        VALUES (@jobType, @interviewId, @payload::jsonb, @dedupeKey, @maxAttempts, COALESCE(@runAfter, now()))
        ON CONFLICT (dedupe_key) DO NOTHING
        RETURNING id
        """;

    /// <summary>Фиксация обработки dead-letter. Идемпотентна.</summary>
    public const string MarkHandled = """
        UPDATE background_job SET handled_at = COALESCE(handled_at, now()), updated_at = now()
        WHERE id = @id AND status = 'dead'
        """;
}
