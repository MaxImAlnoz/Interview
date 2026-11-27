namespace InterviewForge.Infrastructure.Worker;

/// <summary>
/// SQL задания evaluate_answer (ТЗ v1.2 §6.2, §8, §10.2, §10.4, §10.5, §12.3; патч P10, P11).
/// Порядок блокировок: interview → (turn/answer) → background_job. Здесь блокируется только interview, затем job (fenced Succeed / MarkHandled).
/// Без интерполяции строк: tools/evaluate_verify.py читает константы регулярным выражением.
/// </summary>
public static class EvaluationJobsSql
{
    /// <summary>Чтение без блокировок (короткая tx 1). interview.status, turn_id, question_text, answer text, text_normalized.</summary>
    public const string ReadForEvaluate = """
        SELECT i.status, a.turn_id, t.question_text, a.text, a.text_normalized
        FROM answer a
        JOIN turn t ON t.id = a.turn_id
        JOIN interview i ON i.id = a.interview_id
        WHERE a.id = @answerId
        """;

    /// <summary>Критерии и закреплённые версии, выбранные для хода. criterion_id, version_id, statement, dimension, level.</summary>
    public const string CriteriaForTurn = """
        SELECT c.id, v.id, v.statement, c.dimension, c.level
        FROM turn_criterion tc
        JOIN criterion c ON c.id = tc.criterion_id
        JOIN criterion_version v ON v.id=tc.criterion_version_id
        WHERE tc.turn_id = @turnId
        ORDER BY c.id
        """;

    /// <summary>
    /// Результат критерия. UNIQUE(answer_id, criterion_id): повтор после потери аренды ничего не перезаписывает (§8.7).
    /// is_late = интервью уже completed (§8.8): диагностический результат без applied_at.
    /// </summary>
    public const string InsertResult = """
        INSERT INTO evaluation_result (answer_id, criterion_id, criterion_version_id, coverage_status, s,
                                       factual_errors, evidence_fragments, explanation, prompt_version, is_late)
        VALUES (@answerId, @criterionId, @versionId, @coverageStatus, @s,
                @factualErrors::jsonb, @fragments::jsonb, @explanation, @promptVersion, @isLate)
        ON CONFLICT (answer_id, criterion_id) DO NOTHING
        """;

    /// <summary>Диагностика попытки (отклонённый ответ AI, отброшенный фрагмент, dead-letter).</summary>
    public const string InsertError = """
        INSERT INTO evaluation_error (answer_id, job_id, attempt, code, details)
        VALUES (@answerId, @jobId, @attempt, @code, @details::jsonb)
        """;

    /// <summary>
    /// Сколько принятых ответов интервью ещё ждут оценку (§10.2): нет строки evaluation_result и нет dead-задания с handled_at.
    /// Отсутствие строки само по себе не означает ожидание — смотрим задание. 0 = все оценки готовы.
    /// </summary>
    public const string CountNotReady = """
        SELECT count(*) FROM answer a
        WHERE a.interview_id = @interviewId
          AND NOT EXISTS (SELECT 1 FROM evaluation_result r WHERE r.answer_id = a.id)
          AND NOT EXISTS (SELECT 1 FROM background_job j
                          WHERE j.dedupe_key = 'evaluate:' || a.id::text AND j.status = 'dead' AND j.handled_at IS NOT NULL)
        """;

    /// <summary>
    /// Пробуждение finalize (§10.4 п.4): только pending-задание, которое ещё не должно запуститься. Вызывается под блокировкой interview.
    /// 0 строк — finalize не создан / уже запущен / уже на «сейчас»: ничего не делаем.
    /// </summary>
    public const string WakeFinalize = """
        UPDATE background_job SET run_after = now(), updated_at = now()
        WHERE dedupe_key = 'finalize_interview:' || @interviewId::text AND status = 'pending' AND run_after > now()
        """;
}
