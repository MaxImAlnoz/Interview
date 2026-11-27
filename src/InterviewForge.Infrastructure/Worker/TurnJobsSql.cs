namespace InterviewForge.Infrastructure.Worker;

/// <summary>
/// SQL заданий generate_turn и route_answer + decideNextStep (ТЗ v1.2 §4, §7.8 из патча P2, P1, P9, P11).
/// Порядок блокировок: interview → turn → background_job (job блокируется последним — fenced Succeed в конце транзакции).
/// Ключи config_snapshot, которые читает Worker: max_turns (по умолчанию 12), max_followups (по умолчанию 2).
/// Без интерполяции строк: tools/worker_verify.py читает константы регулярным выражением.
/// </summary>
public static class TurnJobsSql
{
    /// <summary>InterviewLock + конфиг. status, max_turns, max_followups.</summary>
    public const string LockInterviewCfg = """
        SELECT status,
               COALESCE((config_snapshot->>'max_turns')::int, 12),
               COALESCE((config_snapshot->>'max_followups')::int, 2)
        FROM interview WHERE id = @id FOR UPDATE
        """;

    /// <summary>Чтение без блокировок для короткой первой транзакции generate_turn. interview.status, turn.status, max_followups, profile_snapshot.</summary>
    public const string ReadForGenerate = """
        SELECT i.status, t.status, COALESCE((i.config_snapshot->>'max_followups')::int, 2), i.profile_snapshot::text
        FROM turn t JOIN interview i ON i.id = t.interview_id
        WHERE t.id = @turnId AND t.interview_id = @interviewId
        """;

    /// <summary>
    /// Ступенчатый планировщик (§5, P7). Возвращает только кандидатов на первой непустой ступени.
    /// Ступени: критичные цели (0), баланс измерений (1), прочие цели (2), диагностика границы уровня (3),
    /// слабые критерии из истории (4). AI получает до пяти кандидатов только с минимальной доступной ступени.
    /// </summary>
    public const string Candidates = """
        WITH target AS (
          SELECT p.id AS profile_id, COALESCE(i.config_snapshot->>'target_level',p.target_level) AS level, lower(trim(p.role)) AS role_key,
                 COALESCE((i.config_snapshot->'scoring'->>'half_life_days')::float8,90.0) AS half_life_days,
                 COALESCE((i.config_snapshot->'scoring'->>'prior_alpha')::float8,1.0) AS prior_alpha,
                 COALESCE((i.config_snapshot->'scoring'->>'prior_beta')::float8,1.0) AS prior_beta
          FROM test_profile p JOIN interview i ON i.profile_id=p.id WHERE i.id=@interviewId
        ), eligible AS (
          SELECT cr.id AS criterion_id, cr.dimension, cr.level, cv.id AS version_id, cv.statement, cv.weight,
                 cv.is_critical, cv.fallback_question
          FROM interview_criterion_coverage ic
          JOIN criterion cr ON cr.id=ic.criterion_id
          JOIN criterion_version cv ON cv.id=ic.criterion_version_id
          WHERE ic.interview_id=@interviewId
        ), pool AS (
          SELECT c.criterion_id, 'follow_up'::text AS action,
            CASE WHEN e.is_critical AND c.required THEN 0 ELSE 2 END AS stage, e.dimension
          FROM interview_criterion_coverage c
          JOIN eligible e ON e.criterion_id=c.criterion_id
          WHERE c.interview_id=@interviewId AND c.required AND c.routing_covered
            AND c.followups_used < @maxFollowups
            AND c.criterion_id=(SELECT criterion_id FROM turn WHERE interview_id=@interviewId AND status='completed' ORDER BY seq DESC LIMIT 1)
          UNION ALL
          SELECT c.criterion_id,'new'::text,
            CASE WHEN e.is_critical AND c.required THEN 0
              WHEN (SELECT count(*) FROM turn t JOIN criterion c2 ON c2.id=t.criterion_id
                    WHERE t.interview_id=c.interview_id AND t.status='completed' AND c2.dimension=e.dimension)
                 < (SELECT count(*)/4 FROM turn t WHERE t.interview_id=c.interview_id AND t.status='completed') THEN 1
              ELSE 2 END,e.dimension
          FROM interview_criterion_coverage c JOIN eligible e ON e.criterion_id=c.criterion_id
          WHERE c.interview_id=@interviewId AND c.required AND NOT c.routing_covered
            AND NOT EXISTS(SELECT 1 FROM turn t WHERE t.interview_id=c.interview_id AND t.criterion_id=c.criterion_id AND t.status IN ('awaiting_answer','routing','completed'))
          UNION ALL
          SELECT e.criterion_id,'new'::text,3,e.dimension
          FROM eligible e JOIN interview_criterion_coverage c ON c.interview_id=@interviewId AND c.criterion_id=e.criterion_id
          CROSS JOIN target tg
          WHERE e.level=CASE tg.level WHEN 'Senior' THEN 'Middle' WHEN 'Middle' THEN 'Junior' ELSE 'Junior' END
            AND e.is_critical
            AND NOT c.required AND NOT c.routing_covered
            AND NOT EXISTS(SELECT 1 FROM turn t WHERE t.interview_id=@interviewId AND t.criterion_id=e.criterion_id AND t.status IN ('awaiting_answer','routing','completed'))
          UNION ALL
          SELECT e.criterion_id,'new'::text,4,e.dimension FROM eligible e JOIN criterion cr ON cr.id=e.criterion_id
          JOIN competency_mastery_cache mc ON mc.competency_id=cr.competency_id AND mc.dimension=cr.dimension AND mc.level=cr.level
          JOIN target tg ON mc.profile_id=tg.profile_id
          WHERE (tg.prior_alpha + (mc.alpha-tg.prior_alpha) * power(0.5, greatest(0, extract(epoch FROM (now()-mc.as_of)) / 86400.0) / tg.half_life_days)) /
                ((tg.prior_alpha + (mc.alpha-tg.prior_alpha) * power(0.5, greatest(0, extract(epoch FROM (now()-mc.as_of)) / 86400.0) / tg.half_life_days)) +
                 (tg.prior_beta + (mc.beta-tg.prior_beta) * power(0.5, greatest(0, extract(epoch FROM (now()-mc.as_of)) / 86400.0) / tg.half_life_days))) < 0.5
            AND NOT EXISTS(SELECT 1 FROM interview_criterion_coverage c WHERE c.interview_id=@interviewId AND c.criterion_id=e.criterion_id AND c.routing_covered)
            AND NOT EXISTS(SELECT 1 FROM turn t WHERE t.interview_id=@interviewId AND t.criterion_id=e.criterion_id AND t.status IN ('awaiting_answer','routing','completed'))
        ), candidates AS (
          SELECT p.*,CASE WHEN p.stage=2 THEN
            row_number() OVER (PARTITION BY p.stage ORDER BY
              (SELECT count(*) FROM turn t JOIN criterion c2 ON c2.id=t.criterion_id
               WHERE t.interview_id=@interviewId AND t.status='completed' AND c2.dimension=p.dimension),p.dimension,p.criterion_id)
            ELSE row_number() OVER (PARTITION BY p.stage ORDER BY p.dimension,p.criterion_id) END AS rank_in_stage
          FROM pool p
        ), selected AS (SELECT min(stage) AS stage FROM candidates)
        SELECT p.criterion_id, p.action, e.version_id, e.statement, e.weight, e.is_critical, e.fallback_question, p.stage
        FROM candidates p CROSS JOIN selected s
        JOIN eligible e ON e.criterion_id=p.criterion_id
        WHERE p.stage=s.stage AND p.rank_in_stage<=5
        ORDER BY p.rank_in_stage
        """;

    /// <summary>Полный снимок целей на момент принятия решения о следующем вопросе (§5.6).</summary>
    public const string CoverageSnapshot = """
        SELECT c.criterion_id, c.required, c.routing_covered, c.final_covered, c.followups_used
        FROM interview_criterion_coverage c
        WHERE c.interview_id = @interviewId
        ORDER BY c.criterion_id
        """;

    /// <summary>Лимит ходов: считаются ходы с вопросом (не failed/abandoned/generating).</summary>
    public const string CountTurns = """
        SELECT count(*) FROM turn
        WHERE interview_id = @interviewId AND status IN ('awaiting_answer', 'routing', 'completed')
        """;

    /// <summary>Ход под блокировкой (после InterviewLock). status, routing_skipped, criterion_id.</summary>
    public const string LockTurnFull = """
        SELECT status, routing_skipped, criterion_id FROM turn
        WHERE id = @turnId AND interview_id = @interviewId FOR UPDATE
        """;

    /// <summary>Ранняя проверка аренды без блокировки; решающая проверка — fenced Succeed/Defer в конце транзакции.</summary>
    public const string LeaseValid = """
        SELECT 1 FROM background_job
        WHERE id = @id AND status = 'running' AND locked_by = @worker AND lease_token = @leaseToken AND locked_until > now()
        """;

    // ── generate_turn ──

    /// <summary>0 строк = ход уже не generating.</summary>
    public const string ApplyQuestion = """
        UPDATE turn SET criterion_id = @criterionId, action = @action, question_text = @question,
               question_source = @source, planning_snapshot = @snapshot::jsonb, status = 'awaiting_answer'
        WHERE id = @turnId AND status = 'generating'
        """;

    public const string InsertTurnCriterion = """
        INSERT INTO turn_criterion (turn_id, criterion_id, criterion_version_id) VALUES (@turnId, @criterionId, @versionId) ON CONFLICT DO NOTHING
        """;

    public const string BumpFollowup = """
        UPDATE interview_criterion_coverage SET followups_used = followups_used + 1
        WHERE interview_id = @interviewId AND criterion_id = @criterionId
        """;

    /// <summary>Ход без fallback: generating → failed (не abandoned: §4.4).</summary>
    public const string FailTurn = "UPDATE turn SET status = 'failed' WHERE id = @turnId AND status = 'generating'";

    // ── route_answer ──

    /// <summary>Чтение без блокировок (короткая tx 1). interview.status, turn_id, turn.status, routing_skipped, criterion_id, question_text, answer text.</summary>
    public const string ReadForRoute = """
        SELECT i.status, t.id, t.status, t.routing_skipped, t.criterion_id, t.question_text, a.text
        FROM answer a
        JOIN turn t ON t.id = a.turn_id
        JOIN interview i ON i.id = a.interview_id
        WHERE a.id = @answerId
        """;

    public const string CriterionStatement = """
        SELECT cv.statement FROM turn_criterion tc
        JOIN criterion_version cv ON cv.id=tc.criterion_version_id
        WHERE tc.turn_id=@turnId AND tc.criterion_id=@criterionId
        """;

    /// <summary>Повторное выполнение (после потери аренды) не создаёт второй RoutingAssessment: UNIQUE(answer_id).</summary>
    public const string SaveRouting = """
        INSERT INTO routing_assessment (answer_id, result) VALUES (@answerId, @result::jsonb)
        ON CONFLICT (answer_id) DO NOTHING
        """;

    /// <summary>Покрытие для маршрутизации только растёт.</summary>
    public const string MarkRoutingCovered = """
        UPDATE interview_criterion_coverage SET routing_covered = routing_covered OR @covered
        WHERE interview_id = @interviewId AND criterion_id = @criterionId
        """;

    /// <summary>routing → completed. 0 строк = ход уже не routing либо routing_skipped.</summary>
    public const string CompleteRoutedTurn = """
        UPDATE turn SET status = 'completed', routing_covered = @covered
        WHERE id = @turnId AND status = 'routing' AND NOT routing_skipped
        """;

    /// <summary>Заполняет coverageAfter после routing/evaluation; безопасен при любом порядке воркеров.</summary>
    public const string UpdatePlanningCoverageAfter = """
        UPDATE turn t SET planning_snapshot = jsonb_set(COALESCE(t.planning_snapshot, '{}'::jsonb), '{coverageAfter}',
          (SELECT jsonb_build_object(
             'routingCovered', t.routing_covered,
             'evaluationComplete', count(r.id) = count(tc.criterion_id),
             'evaluations', COALESCE(jsonb_agg(jsonb_build_object('criterionId',tc.criterion_id,'status',r.coverage_status,'s',r.s)
               ORDER BY tc.criterion_id) FILTER (WHERE r.id IS NOT NULL), '[]'::jsonb),
             'coverage', COALESCE((SELECT jsonb_agg(jsonb_build_object('criterionId',c.criterion_id,'required',c.required,
               'routingCovered',c.routing_covered,'finalCovered',c.final_covered,'followupsUsed',c.followups_used)
               ORDER BY c.criterion_id) FROM interview_criterion_coverage c WHERE c.interview_id=t.interview_id), '[]'::jsonb))
           FROM turn_criterion tc LEFT JOIN evaluation_result r ON r.answer_id=@answerId AND r.criterion_id=tc.criterion_id AND NOT r.is_late
           WHERE tc.turn_id=t.id), true)
        WHERE t.id=@turnId AND t.planning_snapshot IS NOT NULL
        """;
}
