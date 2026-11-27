namespace InterviewForge.Domain.Rules;

/// <param name="Priority">чем меньше, тем важнее (порядок ступеней планировщика)</param>
public record CoverageGoal(Guid CriterionId, Guid CriterionVersionId, Guid CompetencyId, bool IsTargetLevel, bool Critical, int Priority);

public record CoverageFit(IReadOnlyList<CoverageGoal> Goals, bool Partial);

public static class CoveragePlanner
{
    /// <summary>Вес цели при проверке реализуемости (P8): критичная = 3, некритичная = 1.</summary>
    public static int Cost(CoverageGoal g) => g.Critical ? 3 : 1;

    /// <summary>
    /// Reserve the minimum critical-competency sample first (up to two target-level criteria and one lower-level criterion),
    /// then use remaining capacity by priority. If even the minimum cannot fit, keep the plan explicit and partial.
    /// </summary>
    public static CoverageFit FitToBudget(IEnumerable<CoverageGoal> goals, int maxTurns, int reserve)
    {
        var budget = maxTurns - reserve;
        if (budget < 0) throw new ArgumentOutOfRangeException(nameof(reserve), "reserve больше maxTurns");
        var ordered = goals.OrderBy(g => g.Priority).ThenByDescending(g => g.Critical).ToList();
        var kept = new List<CoverageGoal>();
        int used = 0; bool partial = false;

        var reserved = ordered.Where(g => g.Critical)
            .GroupBy(g => g.CompetencyId)
            .OrderBy(g => g.Min(x => x.Priority))
            .SelectMany(g => g.Where(x => x.IsTargetLevel).Take(2).Concat(g.Where(x => !x.IsTargetLevel).Take(1)))
            .DistinctBy(g => g.CriterionId)
            .ToList();

        foreach (var g in reserved)
        {
            if (used + Cost(g) <= budget) { kept.Add(g); used += Cost(g); }
            else partial = true;
        }

        foreach (var g in ordered)
        {
            if (kept.Any(x => x.CriterionId == g.CriterionId)) continue;
            if (used + Cost(g) <= budget) { kept.Add(g); used += Cost(g); }
            else partial = true;   // пропускаем эту цель, но более дешёвые ниже по приоритету ещё могут войти
        }
        return new CoverageFit(kept, partial);
    }
}
