using InterviewForge.Domain.Enums;

namespace InterviewForge.Domain.Rules;

/// <summary>Группа расчёта (competency, dimension, level) — уровни не смешиваются (§8.3).</summary>
public readonly record struct GroupKey(Guid CompetencyId, string Dimension, Level Level);

/// <summary>Результат оценки критерия, готовый к применению (строка evaluation_result + метаданные критерия и его версии).</summary>
public record FinalizeResultRow(Guid ResultId, Guid CriterionId, GroupKey Group, string CoverageStatus, double? S, int Major, int Minor, double Weight);

/// <summary>Содержимое будущего EvidenceEvent (§9.1): s_raw, s_eff (P12) и вес k (§9.4, P6).</summary>
public record AppliedEvidence(Guid ResultId, Guid CriterionId, GroupKey Group, double SRaw, double SEff, double K, double Weight);

public record GroupSummary(GroupKey Group, double S, int Grade, int Criteria);

public static class Finalization
{
    /// <summary>
    /// n_group (P6): число РАЗЛИЧНЫХ критериев группы среди turn_criterion ходов с принятым ответом — в пределах одного интервью.
    /// Не зависит от истории профиля и порядка финализации параллельных интервью.
    /// </summary>
    public static Dictionary<GroupKey, int> NGroups(IEnumerable<(GroupKey Group, Guid CriterionId)> answeredTurnCriteria)
        => answeredTurnCriteria.GroupBy(x => x.Group).ToDictionary(g => g.Key, g => g.Select(x => x.CriterionId).Distinct().Count());

    /// <summary>
    /// Результаты → Evidence. skipped не порождает Evidence (§8.2). Штраф на уровне критерия (P12): s_eff = max(0, s − min(0.15·major + 0.05·minor, 0.30)).
    /// Порядок вывода детерминирован (по ResultId) — важно для воспроизводимости пакетного применения.
    /// </summary>
    public static List<AppliedEvidence> BuildEvidence(IEnumerable<FinalizeResultRow> rows, IReadOnlyDictionary<GroupKey, int> nGroups, ScoringParams p)
    {
        var list = new List<AppliedEvidence>();
        foreach (var r in rows.OrderBy(r => r.ResultId))
        {
            if (r.CoverageStatus == "skipped") continue;
            if (r.S is null) throw new InvalidOperationException($"Результат {r.ResultId} без s при статусе {r.CoverageStatus}");
            var n = nGroups.TryGetValue(r.Group, out var v) ? v : 1;
            list.Add(new AppliedEvidence(r.ResultId, r.CriterionId, r.Group, r.S.Value, Scoring.SEff(r.S.Value, r.Major, r.Minor, p), Math.Round(Scoring.K(n, p), 5), r.Weight));   // k хранится как numeric(8,5)
        }
        return list;
    }

    /// <summary>
    /// Уровень уверенности (§9.7). n_eff — внутренний показатель; в ТЗ формула не задана — стартовое допущение: сумма k по Evidence компетенции.
    /// Высокая: n_eff ≥ 10, ≥ 2 режимов, ≥ 3 сессий; средняя: n_eff ≥ 5, задач ≥ 4, сессий ≥ 2; иначе низкая.
    /// </summary>
    public static string Confidence(double nEff, int tasks, int sessions, int modes)
        => nEff >= 10 && modes >= 2 && sessions >= 3 ? "high"
         : nEff >= 5 && tasks >= 4 && sessions >= 2 ? "medium"
         : "low";

    /// <summary>S группы = взвешенное среднее s_eff; score = round(1 + 4·S) (P12).</summary>
    public static List<GroupSummary> Summaries(IEnumerable<AppliedEvidence> evidence)
        => evidence.GroupBy(e => e.Group)
            .OrderBy(g => g.Key.CompetencyId).ThenBy(g => g.Key.Dimension, StringComparer.Ordinal).ThenBy(g => g.Key.Level)
            .Select(g =>
            {
                var s = Scoring.GroupScore(g.Select(e => new WeightedScore(e.Weight, e.SEff)).ToList());
                return new GroupSummary(g.Key, s, Scoring.Grade(s), g.Select(e => e.CriterionId).Distinct().Count());
            }).ToList();
}

public enum ReadinessVerdict { Confirmed, NotConfirmedGaps, Inconclusive, NoLevelVerdict }

/// <summary>Вход по критичной компетенции: целевой уровень профиля, число оценённых критериев целевого уровня и Beta по уровням.</summary>
public record CriticalCompetencyInput(Guid CompetencyId, string Name, Level Target, int EvaluatedTargetCriteria,
    IReadOnlyDictionary<Level, (double Alpha, double Beta)> ByLevel);

/// <summary>status: confirmed | gap | insufficient_data.</summary>
public record CriticalCompetencyOutcome(Guid CompetencyId, string Name, string Status);

public record ReadinessResult(ReadinessVerdict Verdict, IReadOnlyList<CriticalCompetencyOutcome> Competencies)
{
    public string VerdictCode => Verdict switch
    {
        ReadinessVerdict.Confirmed => "confirmed",
        ReadinessVerdict.NotConfirmedGaps => "not_confirmed_gaps",
        ReadinessVerdict.Inconclusive => "inconclusive",
        _ => "no_level_verdict"
    };
}

/// <summary>Grade Readiness (§15.2, §9.8; патч P5, P13). Не объявляет Junior из-за нехватки данных; высокие баллы не компенсируют критичный провал.</summary>
public static class GradeReadiness
{
    /// <param name="meaningfulAnswers">Принятые ответы, признанные релевантными хотя бы одному критерию (не все критерии skipped).</param>
    public static ReadinessResult Decide(int meaningfulAnswers, IReadOnlyList<CriticalCompetencyInput> critical, ScoringParams p,
        int minMeaningful = 3, int minTargetCriteria = 2)
    {
        var outcomes = new List<CriticalCompetencyOutcome>();
        foreach (var c in critical)
        {
            bool failed = false, missing = false;
            for (var l = Level.Junior; l <= c.Target; l++)
            {
                var hasData = c.ByLevel.TryGetValue(l, out var ab) && !(l == c.Target && c.EvaluatedTargetCriteria < minTargetCriteria);
                if (!hasData) { missing = true; continue; }
                var lower = Scoring.LowerBound(ab.Alpha, ab.Beta, p.IntervalPercent);
                var upper = Scoring.UpperBound(ab.Alpha, ab.Beta, p.IntervalPercent);
                if (lower < p.LevelConfirmLowerBound && upper < p.LevelConfirmLowerBound) failed = true;
                else if (lower < p.LevelConfirmLowerBound) missing = true;
            }
            outcomes.Add(new CriticalCompetencyOutcome(c.CompetencyId, c.Name, failed ? "gap" : missing ? "insufficient_data" : "confirmed"));
        }

        ReadinessVerdict verdict;
        if (meaningfulAnswers < minMeaningful) verdict = ReadinessVerdict.NoLevelVerdict;              // §15.2: вывод об уровне не формируется
        else if (outcomes.Count == 0) verdict = ReadinessVerdict.Inconclusive;                        // нет критичных компетенций — подтверждать нечего
        else if (outcomes.Any(o => o.Status == "gap")) verdict = ReadinessVerdict.NotConfirmedGaps;
        else if (outcomes.Any(o => o.Status == "insufficient_data")) verdict = ReadinessVerdict.Inconclusive;
        else verdict = ReadinessVerdict.Confirmed;
        return new ReadinessResult(verdict, outcomes);
    }
}
