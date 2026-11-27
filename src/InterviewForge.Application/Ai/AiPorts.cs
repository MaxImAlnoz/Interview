using InterviewForge.Domain.Rules;

namespace InterviewForge.Application.Ai;

/// <summary>Допустимый кандидат хода: критерий + действие. Список выдаёт backend, AI только выбирает из него (ТЗ §4.2).</summary>
public record CandidateView(Guid CriterionId, string Action, Guid VersionId, string Statement, decimal Weight,
    bool IsCritical, string? FallbackQuestion, int PlanningStage = 2);

public record QuestionRequest(Guid InterviewId, Guid TurnId, string ProfileSnapshotJson, IReadOnlyList<CandidateView> Candidates)
{
    public Guid? JobId { get; init; }
}

/// <summary>Ответ AI на генерацию. Критерий и действие обязаны входить в выданный набор кандидатов.</summary>
public record QuestionResult(Guid CriterionId, string Action, string QuestionText);

public record RoutingRequest(Guid AnswerId, string Question, string AnswerText, string CriterionStatement)
{
    public Guid? InterviewId { get; init; }
    public Guid? JobId { get; init; }
}

/// <summary>RoutingAssessment (§8.6): только для маршрутизации, профиль не обновляет.</summary>
public record RoutingResult(bool Covered, string Reasoning);

/// <summary>AI вернул невалидную структуру/содержимое: это фактическая ошибка попытки (attempts+1), не defer.</summary>
public class InvalidAiResponseException(string message) : Exception(message);

/// <summary>
/// Предметный интерфейс (§2.3). Не управляет состояниями, покрытием и профилем — только предлагает содержимое.
/// Реальный адаптер к LLM реализован в инфраструктуре; на этапе 6 используются фейки.
/// </summary>
public interface IInterviewProvider
{
    Task<QuestionResult> GenerateQuestionAsync(QuestionRequest request, CancellationToken ct);
    Task<RoutingResult> AssessRoutingAsync(RoutingRequest request, CancellationToken ct);
}

/// <summary>Критерий и закреплённая за ходом версия для оценщика.</summary>
public record EvalCriterionView(Guid CriterionId, Guid VersionId, string Statement, string Dimension, string Level);

/// <summary>Одно задание на ответ (патч P10): оцениваются сразу все критерии хода.</summary>
public record EvaluationRequest(Guid AnswerId, string Question, string AnswerText, IReadOnlyList<EvalCriterionView> Criteria)
{
    public Guid? InterviewId { get; init; }
    public Guid? JobId { get; init; }
}

/// <summary>Сырой результат оценщика + версия промпта (evaluation_result.prompt_version). Валидирует backend (EvaluationValidator).</summary>
public record EvaluationOutput(string PromptVersion, IReadOnlyList<CriterionEvaluation> Results);

/// <summary>Оценщик (§2.3, §16.1). Не пишет в БД и не меняет профиль; реальный адаптер реализован в инфраструктуре.</summary>
public interface IEvaluationProvider
{
    Task<EvaluationOutput> EvaluateAsync(EvaluationRequest request, CancellationToken ct);
}

/// <summary>
/// Запрос текстовой части отчёта (§15.3). SnapshotJson — immutable детерминированная часть; числа и статусы в нём не меняются.
/// Фрагменты ответов внутри snapshot — недоверенные данные пользователя (защита от prompt injection реализована в адаптере).
/// </summary>
public record NarrativeRequest(Guid InterviewId, int ReportVersion, string SnapshotJson)
{
    public Guid? JobId { get; init; }
}

/// <summary>Текст пояснения. Пустой или слишком длинный текст backend считает невалидным ответом (ошибка попытки).</summary>
public record NarrativeResult(string Text);

/// <summary>Провайдер текстовой части отчёта (§2.3, §15.6). Не пишет в БД; реальный адаптер реализован в инфраструктуре.</summary>
public interface IReportProvider
{
    Task<NarrativeResult> BuildNarrativeAsync(NarrativeRequest request, CancellationToken ct);
}
