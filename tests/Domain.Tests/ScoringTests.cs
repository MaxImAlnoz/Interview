using InterviewForge.Domain.Enums;
using InterviewForge.Domain.Rules;
using Xunit;

namespace Domain.Tests;

public class ScoringTests
{
    private static readonly ScoringParams P = new();
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SEff_applies_penalty_with_cap_and_floor()
    {
        Assert.Equal(1.0, Scoring.SEff(1, 0, 0, P), 9);
        Assert.Equal(0.8, Scoring.SEff(1, 1, 1, P), 9);      // 0.15+0.05
        Assert.Equal(0.7, Scoring.SEff(1, 5, 0, P), 9);      // cap 0.30
        Assert.Equal(0.2, Scoring.SEff(0.5, 3, 0, P), 9);    // 0.5 − cap 0.30
        Assert.Equal(0.0, Scoring.SEff(0.0, 1, 0, P), 9);    // не ниже 0
        Assert.Throws<ArgumentOutOfRangeException>(() => Scoring.SEff(0.3, 0, 0, P));
    }

    [Fact]
    public void GroupScore_is_weighted_mean_and_grade_rounds()
    {
        var s = Scoring.GroupScore(new[] { new WeightedScore(1, 1.0), new WeightedScore(3, 0.0) });
        Assert.Equal(0.25, s, 9);
        Assert.Equal(2, Scoring.Grade(s));       // 1 + 4*0.25 = 2
        Assert.Equal(3, Scoring.Grade(0.5));
        Assert.Equal(1, Scoring.Grade(0));
        Assert.Equal(5, Scoring.Grade(1));
        Assert.Equal(4, Scoring.Grade(0.625));   // 3.5 → 4 (от нуля)
        Assert.Throws<ArgumentException>(() => Scoring.GroupScore(Array.Empty<WeightedScore>()));
    }

    [Fact]
    public void K_decreases_only_above_ncap()
    {
        Assert.Equal(1.0, Scoring.K(1, P), 9);
        Assert.Equal(1.0, Scoring.K(3, P), 9);
        Assert.Equal(0.5, Scoring.K(6, P), 9);
    }

    [Fact]
    public void Lambda_gives_half_after_half_life()
    {
        Assert.Equal(0.5, Scoring.TimeWeight(Now.AddDays(-90), Now, P), 9);
        Assert.Equal(1.0, Scoring.TimeWeight(Now, Now, P), 9);
        Assert.Equal(1.0, Scoring.TimeWeight(Now.AddDays(5), Now, P), 9); // будущее не усиливает
    }

    [Fact]
    public void Beta_without_evidence_is_prior_and_fresh_evidence_adds_fully()
    {
        var (a0, b0) = Scoring.Beta(Array.Empty<EvidenceItem>(), Now, P);
        Assert.Equal(1.0, a0, 9); Assert.Equal(1.0, b0, 9);
        var (a, b) = Scoring.Beta(new[] { new EvidenceItem(0.8, 1.0, Now) }, Now, P);
        Assert.Equal(1.8, a, 9); Assert.Equal(1.2, b, 9);
    }

    [Fact]
    public void Decay_never_decays_prior()
    {
        var (a, b) = Scoring.DecayCached(1.8, 1.2, Now.AddDays(-90), Now, P);
        Assert.Equal(1.4, a, 9); Assert.Equal(1.1, b, 9);
        var (a2, b2) = Scoring.DecayCached(1.0, 1.0, Now.AddDays(-1000), Now, P);
        Assert.Equal(1.0, a2, 9); Assert.Equal(1.0, b2, 9);
    }

    [Fact]
    public void BetaCdf_known_values_and_quantile()
    {
        Assert.Equal(0.75, BetaMath.Cdf(0.5, 1, 2), 9);
        Assert.Equal(0.5, BetaMath.Cdf(0.5, 5, 5), 9);
        Assert.Equal(0.1, BetaMath.Cdf(BetaMath.Quantile(0.1, 7, 3), 7, 3), 9);
        Assert.Equal(0.1, BetaMath.Quantile(0.1, 1, 1), 9);
    }

    [Fact]
    public void LowerBound80_uses_10th_percentile()
    {
        Assert.Equal(0.1, Scoring.LowerBound(1, 1, 80), 9);
    }

    [Fact]
    public void Level_confirmation_needs_all_lower_levels_and_data()
    {
        var strong = (Alpha: 40.0, Beta: 4.0);   // LB ≈ 0.86
        var weak = (Alpha: 3.0, Beta: 3.0);
        var ok = new Dictionary<Level, (double, double)> { [Level.Junior] = strong, [Level.Middle] = strong };
        Assert.True(Scoring.IsLevelConfirmed(Level.Middle, ok, P));
        var lowJunior = new Dictionary<Level, (double, double)> { [Level.Junior] = weak, [Level.Middle] = strong };
        Assert.False(Scoring.IsLevelConfirmed(Level.Middle, lowJunior, P));
        var missing = new Dictionary<Level, (double, double)> { [Level.Middle] = strong };
        Assert.False(Scoring.IsLevelConfirmed(Level.Middle, missing, P));
    }
}

public class BackoffTests
{
    [Fact]
    public void Delay_grows_is_capped_and_never_zero()
    {
        Assert.Equal(2.5, Backoff.Delay(1, 0).TotalSeconds, 9);
        Assert.Equal(5.0, Backoff.Delay(1, 1).TotalSeconds, 9);
        Assert.Equal(10.0, Backoff.Delay(2, 1).TotalSeconds, 9);
        Assert.Equal(300.0, Backoff.Delay(20, 1).TotalSeconds, 9);
        Assert.True(Backoff.Delay(20, 0).TotalSeconds > 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => Backoff.Delay(0, 0));
    }
}

public class InterviewRulesTests
{
    [Fact]
    public void Normalize_trims_unifies_newlines_and_collapses_spaces()
    {
        Assert.Equal("a b\nc", TextNormalizer.Normalize("  a   b\r\nc \t "));
        Assert.Equal("a\n\nb", TextNormalizer.Normalize("a\n\nb"));
        Assert.Equal("a b", TextNormalizer.Normalize("a \t b"));
    }

    private static CoverageGoal G(bool crit, int pr) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), true, crit, pr);

    [Fact]
    public void FitToBudget_keeps_all_when_feasible()
    {
        var fit = CoveragePlanner.FitToBudget(new[] { G(true, 1), G(false, 2), G(false, 3) }, 12, 2);
        Assert.Equal(3, fit.Goals.Count);
        Assert.False(fit.Partial);
    }

    [Fact]
    public void FitToBudget_trims_lowest_priority_and_sets_partial()
    {
        // бюджет 12−2=10: 3 критичных (9) + 1 некритичная (1) = 10; пятая цель не помещается
        var goals = new[] { G(true, 1), G(true, 2), G(true, 3), G(false, 4), G(false, 5) };
        var fit = CoveragePlanner.FitToBudget(goals, 12, 2);
        Assert.Equal(4, fit.Goals.Count);
        Assert.True(fit.Partial);
        Assert.Equal(goals[3].CriterionId, fit.Goals[3].CriterionId);
    }

    [Fact]
    public void FitToBudget_zero_budget_gives_empty_partial()
    {
        var fit = CoveragePlanner.FitToBudget(new[] { G(false, 1) }, 2, 2);
        Assert.Equal(0, fit.Goals.Count);
        Assert.True(fit.Partial);
        Assert.Throws<ArgumentOutOfRangeException>(() => CoveragePlanner.FitToBudget(new[] { G(false, 1) }, 1, 2));
    }

    [Fact]
    public void FitToBudget_reserves_target_and_lower_level_for_critical_competency()
    {
        var competency = Guid.NewGuid();
        var target1 = new CoverageGoal(Guid.NewGuid(), Guid.NewGuid(), competency, true, true, 1);
        var target2 = new CoverageGoal(Guid.NewGuid(), Guid.NewGuid(), competency, true, true, 2);
        var target3 = new CoverageGoal(Guid.NewGuid(), Guid.NewGuid(), competency, true, true, 3);
        var lower = new CoverageGoal(Guid.NewGuid(), Guid.NewGuid(), competency, false, true, 4);
        var fit = CoveragePlanner.FitToBudget([target1, target2, target3, lower], 12, 3);
        Assert.Equal(new[] { target1.CriterionId, target2.CriterionId, lower.CriterionId },
            fit.Goals.Select(g => g.CriterionId).ToArray());
        Assert.True(fit.Partial);
    }
}
