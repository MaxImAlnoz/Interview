using Npgsql;

namespace InterviewForge.Infrastructure.Worker;

public sealed record ReconcilerOptions(TimeSpan Interval, TimeSpan IdleTimeout, int GenerateMaxAttempts,
    int RouteMaxAttempts, int FinalizeMaxAttempts, int FinalizeMaxRecoveryCycles,
    int BuildReportMaxAttempts = 3, int FinalizeDeadlineMinutes = 15)
{
    public void Validate()
    {
        if (Interval <= TimeSpan.Zero || IdleTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(Interval));
        if (GenerateMaxAttempts < 1 || RouteMaxAttempts < 1 || FinalizeMaxAttempts < 1 || FinalizeMaxRecoveryCycles < 0 ||
            BuildReportMaxAttempts < 1 || FinalizeDeadlineMinutes < 1)
            throw new ArgumentOutOfRangeException(nameof(GenerateMaxAttempts));
    }
}

public sealed record ReconcileResult(int GenerateJobs, int RouteJobs, int FinalizeJobs, int RecoveredFinalizations, int FailedInterviews,
    int UnhandledDeadJobs, int ExpiredRunningJobs, int StuckEvaluations, int UnappliedEvaluations, int MissingReports,
    int StaleInterviews);

/// <summary>Idempotent recovery scans from TZ §13.2. All repairs are conditional and deduplicated.</summary>
public sealed class Reconciler(NpgsqlDataSource db, ReconcilerOptions options, InterviewForge.Infrastructure.Interviews.InterviewService interviews)
{
    public async Task<ReconcileResult> RunOnceAsync(CancellationToken ct = default)
    {
        options.Validate();
        await using var c = await db.OpenConnectionAsync(ct);
        var generated = await ScalarAsync(c, Sql.GenerateMissingTurn, ct, ("maxAttempts", options.GenerateMaxAttempts));
        var routed = await ScalarAsync(c, Sql.CreateMissingRoute, ct, ("maxAttempts", options.RouteMaxAttempts));
        var finalized = await ScalarAsync(c, Sql.CreateMissingFinalize, ct, ("maxAttempts", options.FinalizeMaxAttempts));
        var recovered = await ScalarAsync(c, Sql.RecoverDeadFinalize, ct,
            ("maxAttempts", options.FinalizeMaxAttempts), ("maxRecovery", options.FinalizeMaxRecoveryCycles));
        var failed = await ScalarAsync(c, Sql.FailExhaustedFinalize, ct, ("maxRecovery", options.FinalizeMaxRecoveryCycles));
        var stale = await FinishIdleAsync(c, ct);
        var dead = await ScalarAsync(c, Sql.CountUnhandledDead, ct);
        var expired = await ScalarAsync(c, Sql.CountExpiredRunning, ct);
        var stuck = await ScalarAsync(c, Sql.CountStuckEvaluations, ct);
        var unapplied = await ScalarAsync(c, Sql.CountUnappliedResults, ct);
        var reports = await ScalarAsync(c, Sql.CreateMissingReports, ct, ("maxAttempts", options.BuildReportMaxAttempts));
        return new(generated, routed, finalized, recovered, failed, dead, expired, stuck, unapplied, reports, stale);
    }

    private static async Task<int> ScalarAsync(NpgsqlConnection c, string sql, CancellationToken ct, params (string Name, object Value)[] values)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    private async Task<int> FinishIdleAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);
        var candidates = new List<Guid>();
        await using (var cmd = new NpgsqlCommand(Sql.IdleCandidates, conn, tx))
        {
            cmd.Parameters.AddWithValue("idleSeconds", options.IdleTimeout.TotalSeconds);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) candidates.Add(reader.GetGuid(0));
        }
        foreach (var id in candidates)
            await interviews.EnterFinishingAsync(conn, tx, id, "idle", options.FinalizeDeadlineMinutes, options.FinalizeMaxAttempts, ct);
        await tx.CommitAsync(ct);
        return candidates.Count;
    }

    public static class Sql
    {
        // An accepted answer with a routing turn but no live route job must be routed again.
        // The answer id is the idempotency key, matching InterviewService and P4.
        public const string CreateMissingRoute = """
            WITH candidates AS (
              SELECT i.id AS interview_id, a.id AS answer_id
              FROM interview i
              JOIN turn t ON t.interview_id=i.id AND t.status='routing' AND NOT t.routing_skipped
              JOIN answer a ON a.turn_id=t.id
              WHERE i.status='active'
                AND NOT EXISTS (SELECT 1 FROM background_job j WHERE j.dedupe_key='route_answer:'||a.id::text)
              ORDER BY i.last_activity_at FOR UPDATE OF i SKIP LOCKED LIMIT 100
            ), jobs AS (
              INSERT INTO background_job(job_type,interview_id,payload,dedupe_key,max_attempts)
              SELECT 'route_answer',interview_id,jsonb_build_object('answerId',answer_id),
                'route_answer:'||answer_id,@maxAttempts FROM candidates
              ON CONFLICT(dedupe_key) DO NOTHING RETURNING 1
            ) SELECT count(*) FROM jobs
            """;

        // P13.3: only create a turn when no open turn or active route/generation job exists.
        public const string GenerateMissingTurn = """
            WITH candidates AS (
              SELECT i.id FROM interview i
              WHERE i.status='active'
                AND NOT EXISTS (SELECT 1 FROM turn t WHERE t.interview_id=i.id AND t.status IN ('generating','awaiting_answer','routing'))
                AND NOT EXISTS (SELECT 1 FROM background_job j WHERE j.interview_id=i.id AND j.job_type IN ('generate_turn','route_answer') AND j.status IN ('pending','running'))
              ORDER BY i.last_activity_at FOR UPDATE SKIP LOCKED LIMIT 100
            ), new_turns AS (
              INSERT INTO turn(interview_id,seq,status)
              SELECT i.id, COALESCE((SELECT max(t.seq)+1 FROM turn t WHERE t.interview_id=i.id),1),'generating'
              FROM candidates i RETURNING id,interview_id
            ), jobs AS (
              INSERT INTO background_job(job_type,interview_id,payload,dedupe_key,max_attempts)
              SELECT 'generate_turn',interview_id,jsonb_build_object('turnId',id),'generate_turn:'||id,@maxAttempts FROM new_turns
              ON CONFLICT(dedupe_key) DO NOTHING RETURNING 1
            ) SELECT count(*) FROM jobs
            """;

        public const string CreateMissingFinalize = """
            WITH candidates AS (
              SELECT i.id FROM interview i WHERE i.status='finishing'
                AND NOT EXISTS (SELECT 1 FROM background_job j WHERE j.interview_id=i.id AND j.job_type='finalize_interview' AND j.status IN ('pending','running'))
              ORDER BY i.finishing_since FOR UPDATE SKIP LOCKED LIMIT 100
            ), jobs AS (
              INSERT INTO background_job(job_type,interview_id,payload,dedupe_key,max_attempts)
              SELECT 'finalize_interview',id,'{}'::jsonb,'finalize_interview:'||id,@maxAttempts FROM candidates
              ON CONFLICT(dedupe_key) DO NOTHING RETURNING 1
            ) SELECT count(*) FROM jobs
            """;

        public const string RecoverDeadFinalize = """
            WITH dead AS (
              SELECT j.id FROM background_job j JOIN interview i ON i.id=j.interview_id
              WHERE j.job_type='finalize_interview' AND j.status='dead' AND j.handled_at IS NULL
                AND i.status='finishing' AND j.recovery_count < @maxRecovery
              ORDER BY j.updated_at FOR UPDATE OF j SKIP LOCKED LIMIT 100
            ), upd AS (
              UPDATE background_job j SET status='pending', attempts=0, recovery_count=recovery_count+1,
                run_after=now(), locked_by=NULL, locked_until=NULL, lease_token=lease_token+1, updated_at=now()
              FROM dead d WHERE j.id=d.id RETURNING 1
            ) SELECT count(*) FROM upd
            """;

        public const string FailExhaustedFinalize = """
            WITH exhausted AS (
              SELECT j.id,j.interview_id FROM background_job j JOIN interview i ON i.id=j.interview_id
              WHERE j.job_type='finalize_interview' AND j.status='dead' AND j.handled_at IS NULL
                AND i.status='finishing' AND j.recovery_count >= @maxRecovery
              FOR UPDATE OF j,i SKIP LOCKED LIMIT 100
            ), failed AS (
              UPDATE interview i SET status='failed',failure_reason='finalize_exhausted'
              FROM exhausted e WHERE i.id=e.interview_id RETURNING i.id,e.id AS job_id
            ), events AS (
              INSERT INTO interview_event(interview_id,seq,type,payload)
              SELECT i.id,i.last_event_seq+v.n,v.type,v.payload FROM failed f
              JOIN interview i ON i.id=f.id
              CROSS JOIN LATERAL (VALUES (1,'interview.failed','{"reason":"finalize_exhausted"}'::jsonb),
                (2,'alert.finalize_exhausted',jsonb_build_object('jobId',f.job_id))) v(n,type,payload)
              RETURNING interview_id
            ), seqs AS (UPDATE interview i SET last_event_seq=last_event_seq+2 FROM failed f WHERE i.id=f.id RETURNING i.id)
            UPDATE background_job j SET handled_at=now(),updated_at=now() FROM failed f WHERE j.id=f.job_id
            RETURNING 1
            """;

        public const string IdleCandidates = """
            SELECT i.id FROM interview i
            WHERE i.status='active' AND i.last_activity_at < now()-(@idleSeconds * interval '1 second')
              AND EXISTS (SELECT 1 FROM turn t WHERE t.interview_id=i.id AND t.status='awaiting_answer')
            ORDER BY i.last_activity_at
            FOR UPDATE OF i SKIP LOCKED LIMIT 100
            """;

        public const string CountUnhandledDead = "SELECT count(*) FROM background_job WHERE status='dead' AND handled_at IS NULL";
        public const string CountExpiredRunning = "SELECT count(*) FROM background_job WHERE status='running' AND locked_until < now()";
        public const string CountStuckEvaluations = """
            SELECT count(*) FROM answer a JOIN interview i ON i.id=a.interview_id
            WHERE i.status IN ('active','finishing') AND NOT EXISTS (
              SELECT 1 FROM background_job j WHERE j.dedupe_key='evaluate:'||a.id AND (j.status='succeeded' OR (j.status='dead' AND j.handled_at IS NOT NULL)))
            """;
        public const string CountUnappliedResults = "SELECT count(*) FROM evaluation_result WHERE applied_at IS NULL";
        public const string CreateMissingReports = """
            WITH missing AS (
              SELECT i.id AS interview_id, r.report_version
              FROM interview i JOIN interview_report r ON r.interview_id=i.id
              WHERE i.status='completed' AND r.narrative_status='pending'
                AND NOT EXISTS (
                  SELECT 1 FROM background_job j WHERE j.interview_id=i.id AND j.job_type='build_report'
                    AND j.dedupe_key='build_report:'||i.id::text||':'||r.report_version::text
                    AND j.status IN ('pending','running')
                )
              ORDER BY i.id,r.report_version FOR UPDATE OF i SKIP LOCKED LIMIT 100
            ), jobs AS (
              INSERT INTO background_job(job_type,interview_id,payload,dedupe_key,max_attempts)
              SELECT 'build_report',interview_id,jsonb_build_object('reportVersion',report_version),
                'build_report:'||interview_id::text||':'||report_version::text,@maxAttempts FROM missing
              ON CONFLICT(dedupe_key) DO NOTHING RETURNING 1
            ) SELECT count(*) FROM jobs
            """;
    }
}
