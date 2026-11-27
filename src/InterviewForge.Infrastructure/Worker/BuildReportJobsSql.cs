namespace InterviewForge.Infrastructure.Worker;

/// <summary>
/// SQL задания build_report и повторной генерации (ТЗ v1.2 §12.5, §15.5–15.7; патч P11).
/// Порядок блокировок (P11): interview → строка interview_report → своё background_job (fenced).
/// Без интерполяции строк: tools/build_report_verify.py читает константы регулярным выражением.
/// </summary>
public static class BuildReportJobsSql
{
    /// <summary>Чтение отчёта без блокировки (короткая tx перед AI-вызовом). snapshot, narrative_status.</summary>
    public const string ReadReport = """
        SELECT snapshot::text, narrative_status
        FROM interview_report WHERE interview_id = @interviewId AND report_version = @version
        """;

    /// <summary>Блокировка строки отчёта (после interview). narrative_status; пусто = отчёта нет.</summary>
    public const string LockReport = """
        SELECT narrative_status FROM interview_report
        WHERE interview_id = @interviewId AND report_version = @version FOR UPDATE
        """;

    /// <summary>Сохранение текста. Только из pending: ready/unavailable не перезаписываются (идемпотентность). Детерминированная часть не трогается.</summary>
    public const string SaveNarrative = """
        UPDATE interview_report SET narrative = @narrative, narrative_status = 'ready', narrative_error = NULL, narrative_ready_at = now()
        WHERE interview_id = @interviewId AND report_version = @version AND narrative_status = 'pending'
        """;

    /// <summary>Dead-letter (§12.5): текст недоступен, причина сохранена; snapshot остаётся. Только из pending.</summary>
    public const string MarkUnavailable = """
        UPDATE interview_report SET narrative_status = 'unavailable', narrative_error = @error
        WHERE interview_id = @interviewId AND report_version = @version AND narrative_status = 'pending'
        """;

    /// <summary>last_error задания для narrative_error.</summary>
    public const string JobLastError = """
        SELECT COALESCE(last_error, 'build_report: попытки исчерпаны') FROM background_job WHERE id = @id
        """;

    // ── повторная генерация (§15.7) ──

    /// <summary>Интервью под блокировкой: status. Пусто = нет интервью.</summary>
    public const string LockInterviewStatus = """
        SELECT status FROM interview WHERE id = @id FOR UPDATE
        """;

    /// <summary>Последняя версия отчёта: report_version, narrative_status. Пусто = отчёта нет.</summary>
    public const string LatestReport = """
        SELECT report_version, narrative_status FROM interview_report
        WHERE interview_id = @interviewId ORDER BY report_version DESC LIMIT 1
        """;

    /// <summary>Новая версия = копия детерминированного snapshot предыдущей, текст сброшен, narrative_status = pending.</summary>
    public const string InsertNextVersion = """
        INSERT INTO interview_report (interview_id, report_version, snapshot, narrative_status)
        SELECT interview_id, report_version + 1, snapshot, 'pending'
        FROM interview_report WHERE interview_id = @interviewId AND report_version = @fromVersion
        RETURNING report_version
        """;
}
