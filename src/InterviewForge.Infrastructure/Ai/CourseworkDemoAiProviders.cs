using InterviewForge.Application.Ai;
using InterviewForge.Domain.Rules;

namespace InterviewForge.Infrastructure.Ai;

/// <summary>
/// Deterministic presentation adapter used only when InterviewForge:DemoMode=true.
/// It exercises the real interview/queue/report pipeline without claiming to evaluate answers like Gemini.
/// </summary>
public sealed class CourseworkDemoAiProviders : IInterviewProvider, IEvaluationProvider, IReportProvider
{
    public Task<QuestionResult> GenerateQuestionAsync(QuestionRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var candidate = request.Candidates.OrderByDescending(x => x.IsCritical).ThenBy(x => x.PlanningStage).First();
        var type = "practice";
        try
        {
            using var snapshot = System.Text.Json.JsonDocument.Parse(request.ProfileSnapshotJson);
            if (snapshot.RootElement.TryGetProperty("questionType", out var value) && value.GetString() == "theory") type = "theory";
        }
        catch (System.Text.Json.JsonException) { }
        var question = type == "theory"
            ? $"Объясните фундаментальный принцип по теме «{candidate.Statement}». Как он работает и в каких случаях применим?"
            : $"Представьте рабочую ситуацию по теме «{candidate.Statement}»: возникла проблема в проекте. Как вы будете её исследовать, какое решение выберете и как проверите результат?";
        return Task.FromResult(new QuestionResult(candidate.CriterionId, candidate.Action, question));
    }

    public Task<RoutingResult> AssessRoutingAsync(RoutingRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var covered = request.AnswerText.Trim().Length >= 80;
        return Task.FromResult(new RoutingResult(covered,
            covered ? "Демонстрационная эвристика: ответ содержит достаточно текста для продолжения." :
                "Демонстрационная эвристика: попросите кандидата привести больше деталей."));
    }

    public Task<EvaluationOutput> EvaluateAsync(EvaluationRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var answer = request.AnswerText.Trim();
        var status = answer.Length >= 220 ? "revealed" : answer.Length >= 80 ? "partial" : "not_revealed";
        decimal? score = status switch { "revealed" => 1m, "partial" => 0.5m, _ => 0m };
        string[] fragments = answer.Length == 0 ? [] : [answer[..Math.Min(answer.Length, 160)]];
        var results = request.Criteria.Select(c => new CriterionEvaluation(c.CriterionId, status, score,
            Array.Empty<FactualError>(), fragments,
            "Демонстрационная эвристическая оценка по длине ответа; это не оценка Gemini.")).ToArray();
        return Task.FromResult(new EvaluationOutput("coursework-demo-heuristic-v1", results));
    }

    public Task<NarrativeResult> BuildNarrativeAsync(NarrativeRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new NarrativeResult(
            "Демонстрационный отчёт. В этом режиме ответы оцениваются простой эвристикой по длине текста; результаты не являются экспертной оценкой. Для реального анализа отключите DemoMode и используйте настроенный Gemini."));
    }
}
