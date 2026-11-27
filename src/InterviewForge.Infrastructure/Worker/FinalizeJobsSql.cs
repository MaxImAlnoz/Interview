namespace InterviewForge.Infrastructure.Worker;

/// <summary>
/// SQL задания finalize_interview (ТЗ v1.2 §9, §10, §15; патч P4, P5, P6, P11, P12).
/// Порядок блокировок (P11): interview → background_job (своё, fenced) → строки competency_mastery_cache (в детерминированном порядке) → user_competency.
/// Без интерполяции строк: tools/finalize_verify.py читает константы регулярным выражением.
/// </summary>
public static class FinalizeJobsSql
{
    /// <summary>InterviewLock + данные для решения, включая неизменный config snapshot.</summary>
    public const string LockForFinalize = """
        SELECT i.status, i.profile_id, COALESCE(i.finish_reason, ''),
               i.finalize_deadline_at <= now(),
               GREATEST(0, EXTRACT(EPOCH FROM (i.finalize_deadline_at - now())))::float8,
               COALESCE(i.config_snapshot->>'target_level',(SELECT p.target_level FROM test_profile p WHERE p.id = i.profile_id)),
               COALESCE((i.config_snapshot->>'coverage_partial')::boolean, false), i.config_snapshot::text
        FROM interview i WHERE i.id = @id FOR UPDATE
        """;

    /// <summary>Проверка аренды С блокировкой своей строки job (P11: job после interview, до кэша). 0 строк = аренда потеряна.</summary>
    public const string LeaseLock = """
        SELECT 1 FROM background_job
        WHERE id = @id AND status = 'running' AND locked_by = @worker AND lease_token = @leaseToken AND locked_until > now()
        FOR UPDATE
        """;

    /// <summary>
    /// Неприменённые результаты интервью (§10.3 п.8). result_id, criterion_id, version_id, competency_id, dimension, level,
    /// coverage_status, s, major, minor, weight. Поздние (is_late) сюда не входят.
    /// </summary>
    public const string ResultsToApply = """
        SELECT r.id, r.criterion_id, r.criterion_version_id, c.competency_id, c.dimension, c.level, r.coverage_status, r.s::float8,
               (SELECT count(*) FROM jsonb_array_elements(r.factual_errors) e WHERE e->>'severity' = 'major')::int,
               (SELECT count(*) FROM jsonb_array_elements(r.factual_errors) e WHERE e->>'severity' = 'minor')::int,
               v.weight::float8
        FROM evaluation_result r
        JOIN answer a ON a.id = r.answer_id
        JOIN criterion c ON c.id = r.criterion_id
        JOIN criterion_version v ON v.id = r.criterion_version_id
        WHERE a.interview_id = @interviewId AND r.applied_at IS NULL AND NOT r.is_late
        ORDER BY r.id
        """;

    /// <summary>n_group (P6): критерии ходов с принятым ответом. competency_id, dimension, level, criterion_id.</summary>
    public const string AnsweredTurnCriteria = """
        SELECT c.competency_id, c.dimension, c.level, tc.criterion_id
        FROM turn_criterion tc
        JOIN turn t ON t.id = tc.turn_id
        JOIN criterion c ON c.id = tc.criterion_id
        WHERE t.interview_id = @interviewId AND EXISTS (SELECT 1 FROM answer a WHERE a.turn_id = t.id)
        """;

    /// <summary>Шаг 1 §9.6: строка кэша создаётся при необходимости (prior). Вызывается в детерминированном порядке ключей.</summary>
    public const string EnsureCacheRow = """
        INSERT INTO competency_mastery_cache (profile_id, competency_id, dimension, level, alpha, beta, as_of, calculation_version)
        VALUES (@profileId, @competencyId, @dimension, @level, @alpha0, @beta0, now(), @calcVersion)
        ON CONFLICT (profile_id, competency_id, dimension, level) DO NOTHING
        """;

    /// <summary>Шаг 2 §9.6: SELECT ... FOR UPDATE.</summary>
    public const string LockCacheRow = """
        SELECT 1 FROM competency_mastery_cache
        WHERE profile_id = @profileId AND competency_id = @competencyId AND dimension = @dimension AND level = @level
        FOR UPDATE
        """;

    /// <summary>Идемпотентность (§9.3): повтор не создаёт второй EvidenceEvent ни по result_id, ни по ключу.</summary>
    public const string InsertEvidence = """
        INSERT INTO evidence_event (result_id, idempotency_key, profile_id, interview_id, criterion_id, criterion_version_id,
                                    competency_id, dimension, level, s_raw, s_eff, k, calculation_version)
        VALUES (@resultId, 'evidence:' || @resultId::text, @profileId, @interviewId, @criterionId, @versionId,
                @competencyId, @dimension, @level, @sRaw, @sEff, @k, @calcVersion)
        ON CONFLICT DO NOTHING
        """;

    /// <summary>applied_at у всех обработанных результатов, включая skipped (Evidence для них нет, но результат разобран).</summary>
    public const string MarkApplied = "UPDATE evaluation_result SET applied_at = now() WHERE id = ANY(@ids) AND applied_at IS NULL";

    /// <summary>Журнал группы профиля — источник истины (§9.2). s_eff, k, created_at.</summary>
    public const string GroupJournal = """
        SELECT s_eff::float8, k::float8, created_at FROM evidence_event
        WHERE profile_id = @profileId AND competency_id = @competencyId AND dimension = @dimension AND level = @level
        ORDER BY id
        """;

    /// <summary>Журнал по уровню (все измерения) — для подтверждения уровня (§9.8). s_eff, k, created_at.</summary>
    public const string LevelJournal = """
        SELECT s_eff::float8, k::float8, created_at FROM evidence_event
        WHERE profile_id = @profileId AND competency_id = @competencyId AND level = @level
        ORDER BY id
        """;

    /// <summary>Счётчики группы: max(id), число различных интервью (сессий). Пересчитываются из журнала, не инкрементируются (§9.7).</summary>
    public const string GroupStats = """
        SELECT max(id), count(DISTINCT interview_id)::int FROM evidence_event
        WHERE profile_id = @profileId AND competency_id = @competencyId AND dimension = @dimension AND level = @level
        """;

    public const string UpdateCache = """
        UPDATE competency_mastery_cache SET alpha = @alpha, beta = @beta, as_of = now(), last_applied_event_id = @lastEventId,
               calculation_version = @calcVersion, last_recalculated_at = now(), distinct_sessions = @sessions
        WHERE profile_id = @profileId AND competency_id = @competencyId AND dimension = @dimension AND level = @level
        """;

    /// <summary>Счётчики компетенции из журнала: Evidence, Σk, ответы, сессии, целевые критерии и разные режимы.</summary>
    public const string CompetencyStats = """
        SELECT count(*)::int, COALESCE(sum(e.k), 0)::float8, count(DISTINCT r.answer_id)::int, count(DISTINCT e.interview_id)::int,
               count(DISTINCT e.criterion_id) FILTER (WHERE e.level = @targetLevel)::int,
               count(DISTINCT COALESCE(i.config_snapshot->>'mode','practice'))::int
        FROM evidence_event e JOIN evaluation_result r ON r.id = e.result_id
        JOIN interview i ON i.id=e.interview_id
        WHERE e.profile_id = @profileId AND e.competency_id = @competencyId
        """;

    public const string UpsertUserCompetency = """
        INSERT INTO user_competency (profile_id, competency_id, summary, updated_at)
        VALUES (@profileId, @competencyId, @summary::jsonb, now())
        ON CONFLICT (profile_id, competency_id) DO UPDATE SET summary = EXCLUDED.summary, updated_at = now()
        """;

    /// <summary>§7.1, §7.7: покрыт, если определён один из статусов revealed/partial/not_revealed (skipped и отсутствие оценки не покрывают).</summary>
    public const string SetFinalCovered = """
        UPDATE interview_criterion_coverage cov SET final_covered = EXISTS (
            SELECT 1 FROM evaluation_result r JOIN answer a ON a.id = r.answer_id
            WHERE a.interview_id = cov.interview_id AND r.criterion_id = cov.criterion_id
              AND r.coverage_status IN ('revealed', 'partial', 'not_revealed'))
        WHERE cov.interview_id = @interviewId
        """;

    public const string CoverageRows = """
        SELECT cov.criterion_id, cov.required, cov.routing_covered, COALESCE(cov.final_covered, false), cv.statement
        FROM interview_criterion_coverage cov
        JOIN criterion_version cv ON cv.id = cov.criterion_version_id
        WHERE cov.interview_id = @interviewId ORDER BY cov.criterion_id
        """;

    /// <summary>Доказательства для snapshot. result_id, turn_seq, question, criterion_id, version, statement, status, s, fragments, errors, explanation.</summary>
    public const string SnapshotEvidenceRows = """
        SELECT r.id, t.seq, COALESCE(t.question_text, ''), r.criterion_id, cv.version, cv.statement, r.coverage_status, r.s::float8,
               r.evidence_fragments::text, r.factual_errors::text, r.explanation
        FROM evaluation_result r
        JOIN answer a ON a.id = r.answer_id
        JOIN turn t ON t.id = a.turn_id
        JOIN criterion_version cv ON cv.id = r.criterion_version_id
        WHERE a.interview_id = @interviewId AND NOT r.is_late
        ORDER BY t.seq, r.criterion_id
        """;

    /// <summary>Недоступные оценки: принятый ответ без результата. answer_id, turn_seq.</summary>
    public const string UnavailableAnswers = """
        SELECT a.id, t.seq FROM answer a JOIN turn t ON t.id = a.turn_id
        WHERE a.interview_id = @interviewId AND NOT EXISTS (SELECT 1 FROM evaluation_result r WHERE r.answer_id = a.id)
        ORDER BY t.seq
        """;

    /// <summary>Содержательные ответы (§15.2): хотя бы один критерий оценён не как skipped.</summary>
    public const string MeaningfulAnswers = """
        SELECT count(*)::int FROM answer a
        WHERE a.interview_id = @interviewId
          AND EXISTS (SELECT 1 FROM evaluation_result r WHERE r.answer_id = a.id AND r.coverage_status <> 'skipped')
        """;

    public const string AnswerCount = "SELECT count(*)::int FROM answer WHERE interview_id = @interviewId";

    /// <summary>Все критичные компетенции с применимыми утверждёнными критериями профиля, даже если план покрытия их исключил. id, name.</summary>
    public const string CriticalCompetencies = """
        SELECT DISTINCT comp.id, comp.name
        FROM interview i
        JOIN test_profile p ON p.id=i.profile_id
        JOIN competency comp ON comp.is_critical
        WHERE i.id=@interviewId
          AND EXISTS (
            SELECT 1 FROM criterion c
            WHERE c.competency_id=comp.id
              AND c.level IN (COALESCE(i.config_snapshot->>'target_level',p.target_level),
                CASE COALESCE(i.config_snapshot->>'target_level',p.target_level) WHEN 'Senior' THEN 'Middle' WHEN 'Middle' THEN 'Junior' ELSE 'Junior' END)
              AND (NOT EXISTS (SELECT 1 FROM criterion_role cr WHERE cr.criterion_id=c.id)
                   OR EXISTS (SELECT 1 FROM criterion_role cr WHERE cr.criterion_id=c.id AND cr.role_key=lower(trim(p.role))))
              AND (NOT EXISTS (SELECT 1 FROM criterion_technology ct WHERE ct.criterion_id=c.id)
                   OR CASE WHEN i.config_snapshot ? 'technology_ids' THEN
                        EXISTS (SELECT 1 FROM criterion_technology ct WHERE ct.criterion_id=c.id
                          AND ct.technology_id::text IN (SELECT jsonb_array_elements_text(i.config_snapshot->'technology_ids')))
                      ELSE EXISTS (SELECT 1 FROM criterion_technology ct JOIN profile_technology pt ON pt.technology_id=ct.technology_id
                          WHERE ct.criterion_id=c.id AND pt.profile_id=p.id) END)
              AND EXISTS (SELECT 1 FROM criterion_version cv WHERE cv.criterion_id=c.id AND cv.status='approved')
          )
        ORDER BY comp.id
        """;

    public const string CompleteInterview = """
        UPDATE interview SET status = 'completed', completed_at = now() WHERE id = @id AND status = 'finishing'
        """;

    /// <summary>Версия 1; повтор (после потери аренды в другом порядке) не создаёт второй snapshot. narrative_status по умолчанию 'pending'.</summary>
    public const string InsertReport = """
        INSERT INTO interview_report (interview_id, report_version, snapshot) VALUES (@interviewId, 1, @snapshot::jsonb)
        ON CONFLICT (interview_id, report_version) DO NOTHING
        """;

    // ── dead-letter (§12.4, P5) ──

    public const string JobRecoveryCount = "SELECT recovery_count FROM background_job WHERE id = @id";

    /// <summary>P5: исчерпан recovery → failed(finalize_exhausted). Отчёт не создаётся.</summary>
    public const string FailFinalizeExhausted = """
        UPDATE interview SET status = 'failed', failure_reason = 'finalize_exhausted' WHERE id = @id AND status = 'finishing'
        """;
}
