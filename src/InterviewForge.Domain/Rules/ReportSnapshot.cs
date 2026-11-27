using System.Text.Json;
using System.Text.Json.Serialization;

namespace InterviewForge.Domain.Rules;

public record SnapshotEvidence(Guid ResultId, int TurnSeq, string Question, Guid CriterionId, int CriterionVersion, string Statement,
    string CoverageStatus, double? SRaw, double? SEff, IReadOnlyList<string> Fragments, IReadOnlyList<FactualError> FactualErrors, string? Explanation);

public record SnapshotCoverage(Guid CriterionId, bool Required, bool RoutingCovered, bool FinalCovered, string? Statement = null);
public record SnapshotUnavailable(Guid AnswerId, int TurnSeq);

/// <summary>Уверенность по компетенции: счётчики, которые показывает UI (§9.7: n_eff наружу не выводится, поэтому в snapshot его нет).</summary>
public record SnapshotConfidence(Guid CompetencyId, string Level, int Tasks, int Sessions, int Modes);

public record ReportInputs(Guid InterviewId, Guid ProfileId, string TargetLevel, string FinishReason, DateTimeOffset GeneratedAt,
    int AcceptedAnswers, int MeaningfulAnswers, bool CoveragePartial, string CalculationVersion,
    IReadOnlyList<SnapshotEvidence> Evidence, IReadOnlyList<GroupSummary> Groups, IReadOnlyList<SnapshotConfidence> Confidence,
    IReadOnlyList<SnapshotCoverage> Coverage, IReadOnlyList<SnapshotUnavailable> Unavailable, ReadinessResult Readiness,
    IReadOnlyList<string>? Technologies = null, string InterviewLanguage = "ru", string InterviewMode = "practice", string QuestionType = "practice");

/// <summary>
/// Детерминированная часть отчёта (§15.3, §15.4). Результат — immutable JSON: пересчёт профиля старые отчёты не меняет.
/// Общий процент интервью не выводится (§15.1). Рекомендации тренировок и оспаривание в MVP не реализуются.
/// </summary>
public static class ReportSnapshotBuilder
{
    public const int SchemaVersion = 2;
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Build(ReportInputs i)
    {
        var levelVerdict = i.Readiness.Verdict == ReadinessVerdict.NoLevelVerdict ? null : i.Readiness.VerdictCode;   // <3 содержательных ответов → вывода об уровне нет (§15.2)
        var insufficient = i.Readiness.Competencies.Where(c => c.Status == "insufficient_data").Select(c => new { competency_id = c.CompetencyId, name = c.Name }).ToList();
        var obj = new Dictionary<string, object?>
        {
            ["schema_version"] = SchemaVersion,
            ["formula_version"] = i.CalculationVersion,
            ["generated_at"] = i.GeneratedAt.UtcDateTime.ToString("o"),
            ["interview"] = new { id = i.InterviewId, profile_id = i.ProfileId, declared_level = i.TargetLevel, finish_reason = i.FinishReason,
                accepted_answers = i.AcceptedAnswers, meaningful_answers = i.MeaningfulAnswers,
                technologies = i.Technologies ?? Array.Empty<string>(), interview_language = i.InterviewLanguage,
                mode = i.InterviewMode, question_type = i.QuestionType },
            ["criterion_versions"] = i.Evidence.Select(e => new { criterion_id = e.CriterionId, version = e.CriterionVersion }).Distinct().OrderBy(x => x.criterion_id).ToList(),
            ["scores"] = i.Groups.Select(g => new { competency_id = g.Group.CompetencyId, dimension = g.Group.Dimension, level = g.Group.Level.ToString(), s = Math.Round(g.S, 4), score = g.Grade, criteria = g.Criteria }).ToList(),
            ["confidence"] = i.Confidence.Select(c => new { competency_id = c.CompetencyId, level = c.Level, tasks = c.Tasks, sessions = c.Sessions, modes = c.Modes }).ToList(),
            ["grade_readiness"] = new
            {
                declared_level = i.TargetLevel,
                level_verdict = levelVerdict,
                verdict = i.Readiness.VerdictCode,
                critical_competencies = i.Readiness.Competencies.Select(c => new { competency_id = c.CompetencyId, name = c.Name, status = c.Status }).ToList(),
                insufficient_data_competencies = insufficient
            },
            ["evidence"] = i.Evidence.Select(e => new
            {
                turn_seq = e.TurnSeq, question = e.Question, criterion_id = e.CriterionId, criterion_version = e.CriterionVersion, statement = e.Statement,
                status = e.CoverageStatus, s_raw = e.SRaw, s_eff = e.SEff, fragments = e.Fragments, explanation = e.Explanation
            }).ToList(),
            ["gaps"] = i.Evidence.Where(e => e.CoverageStatus is "not_revealed" or "partial")
                .Select(e => new { criterion_id = e.CriterionId, statement = e.Statement, status = e.CoverageStatus }).ToList(),
            ["factual_errors"] = i.Evidence.SelectMany(e => e.FactualErrors.Select(f => new { criterion_id = e.CriterionId, severity = f.Severity, description = f.Description })).ToList(),
            ["unchecked_criteria"] = i.Coverage.Where(c => c.Required && !c.FinalCovered)
                .OrderBy(c => c.CriterionId)
                .Select(c => new { criterion_id = c.CriterionId, statement = c.Statement })
                .ToList(),
            ["coverage"] = new
            {
                partial_plan = i.CoveragePartial,
                required = i.Coverage.Count(c => c.Required),
                final_covered = i.Coverage.Count(c => c.Required && c.FinalCovered),
                discrepancies = i.Coverage.Where(c => c.RoutingCovered != c.FinalCovered).Select(c => new { criterion_id = c.CriterionId, routing_covered = c.RoutingCovered, final_covered = c.FinalCovered }).ToList()   // §7.7
            },
            ["unavailable_evaluations"] = i.Unavailable.Select(u => new { answer_id = u.AnswerId, turn_seq = u.TurnSeq }).ToList()
        };
        return JsonSerializer.Serialize(obj, Json);
    }
}
