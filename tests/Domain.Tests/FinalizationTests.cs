using InterviewForge.Domain.Enums;
using InterviewForge.Domain.Rules;
using Xunit;

namespace Domain.Tests;

public class FinalizationTests
{
    private static readonly ScoringParams P = new();
    private static readonly Guid Comp = Guid.NewGuid();
    private static GroupKey G(Level l = Level.Middle, string d = "K") => new(Comp, d, l);
    private static FinalizeResultRow R(Guid crit, GroupKey g, string status, double? s, int major = 0, int minor = 0, double w = 1)
        => new(Guid.NewGuid(), crit, g, status, s, major, minor, w);

    [Fact]
    public void NGroups_counts_distinct_criteria_per_group()
    {
        var c1 = Guid.NewGuid(); var c2 = Guid.NewGuid(); var c3 = Guid.NewGuid();
        var n = Finalization.NGroups([(G(), c1), (G(), c1), (G(), c2), (G(Level.Senior), c3)]);
        Assert.Equal(2, n[G()]);
        Assert.Equal(1, n[G(Level.Senior)]);
    }

    [Fact]
    public void Skipped_produces_no_evidence_and_penalty_is_per_criterion()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();
        var rows = new[] { R(a, G(), "revealed", 1, major: 1, minor: 1), R(b, G(), "skipped", null), R(c, G(), "partial", 0.5) };
        var ev = Finalization.BuildEvidence(rows, Finalization.NGroups([(G(), a), (G(), b), (G(), c)]), P);
        Assert.Equal(2, ev.Count);
        Assert.Equal(0.8, ev.Single(e => e.CriterionId == a).SEff, 9);      // 1 − (0.15+0.05)
        Assert.Equal(1.0, ev.Single(e => e.CriterionId == a).SRaw, 9);
        Assert.Equal(0.5, ev.Single(e => e.CriterionId == c).SEff, 9);      // штраф критерия a не затрагивает c
    }

    [Fact]
    public void K_drops_when_group_has_more_criteria_than_ncap()
    {
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToList();
        var rows = ids.Select(i => R(i, G(), "revealed", 1)).ToList();
        var ev = Finalization.BuildEvidence(rows, Finalization.NGroups(ids.Select(i => (G(), i))), P);
        Assert.True(ev.All(e => Math.Abs(e.K - 0.5) < 1e-12));              // 6 / 3 = 2 → k = 1/2
    }

    [Fact]
    public void Summaries_use_weighted_mean_of_s_eff_and_round_score()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var rows = new[] { R(a, G(), "revealed", 1, w: 1), R(b, G(), "not_revealed", 0, w: 3) };
        var s = Finalization.Summaries(Finalization.BuildEvidence(rows, Finalization.NGroups([(G(), a), (G(), b)]), P));
        Assert.Single(s);
        Assert.Equal(0.25, s[0].S, 9);
        Assert.Equal(2, s[0].Grade);
        Assert.Equal(2, s[0].Criteria);
    }

    private static CriticalCompetencyInput Crit(Level target, int targetCriteria, params (Level L, double A, double B)[] by)
        => new(Guid.NewGuid(), "c", target, targetCriteria, by.ToDictionary(x => x.L, x => (x.A, x.B)));

    [Fact]
    public void Fewer_than_three_meaningful_answers_gives_no_level_verdict()
    {
        var r = GradeReadiness.Decide(2, [Crit(Level.Junior, 5, (Level.Junior, 30, 1))], P);
        Assert.Equal(ReadinessVerdict.NoLevelVerdict, r.Verdict);
        Assert.Equal("no_level_verdict", r.VerdictCode);
    }

    [Fact]
    public void All_critical_confirmed_gives_confirmed()
    {
        var r = GradeReadiness.Decide(5, [Crit(Level.Middle, 3, (Level.Junior, 30, 1), (Level.Middle, 30, 2))], P);
        Assert.Equal(ReadinessVerdict.Confirmed, r.Verdict);
    }

    [Fact]
    public void Proven_gap_wins_over_insufficient_data_and_high_scores_do_not_compensate()
    {
        var gap = Crit(Level.Junior, 4, (Level.Junior, 1, 20));
        var thin = Crit(Level.Junior, 1, (Level.Junior, 30, 1));
        var good = Crit(Level.Junior, 4, (Level.Junior, 30, 1));
        var r = GradeReadiness.Decide(6, [good, thin, gap], P);
        Assert.Equal(ReadinessVerdict.NotConfirmedGaps, r.Verdict);
        Assert.Equal(new[] { "confirmed", "insufficient_data", "gap" }, r.Competencies.Select(c => c.Status).ToArray());
    }

    [Fact]
    public void Missing_data_without_failures_is_inconclusive_not_a_fail()
    {
        var thin = Crit(Level.Middle, 4, (Level.Middle, 30, 1));                      // нет данных по Junior → нельзя подтвердить, но и не провал
        Assert.Equal(ReadinessVerdict.Inconclusive, GradeReadiness.Decide(6, [thin], P).Verdict);
        Assert.Equal(ReadinessVerdict.Inconclusive, GradeReadiness.Decide(6, [], P).Verdict);   // критичных компетенций нет
    }

    [Fact]
    public void Low_level_failure_counts_even_when_target_level_has_too_few_criteria()
    {
        var c = Crit(Level.Middle, 1, (Level.Junior, 1, 20), (Level.Middle, 30, 1));
        Assert.Equal("gap", GradeReadiness.Decide(6, [c], P).Competencies[0].Status);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 1)]
    public void Sparse_successful_evidence_is_insufficient_not_a_gap(double alpha, double beta)
    {
        var c = Crit(Level.Junior, 3, (Level.Junior, alpha, beta));
        Assert.Equal("insufficient_data", GradeReadiness.Decide(5, [c], P).Competencies[0].Status);
    }

    [Fact]
    public void A_posterior_whose_upper_bound_is_below_threshold_is_a_proven_gap()
    {
        var c = Crit(Level.Junior, 5, (Level.Junior, 1, 20));
        Assert.True(Scoring.UpperBound(1, 20, P.IntervalPercent) < P.LevelConfirmLowerBound);
        Assert.Equal("gap", GradeReadiness.Decide(5, [c], P).Competencies[0].Status);
    }
}

public class ConfidenceAndSnapshotTests
{
    [Fact]
    public void Confidence_levels_follow_9_7()
    {
        Assert.Equal("low", Finalization.Confidence(4.9, 10, 5, 2));
        Assert.Equal("low", Finalization.Confidence(8, 3, 5, 2));
        Assert.Equal("medium", Finalization.Confidence(5, 4, 2, 1));
        Assert.Equal("medium", Finalization.Confidence(12, 6, 3, 1));     // нет двух режимов
        Assert.Equal("high", Finalization.Confidence(10, 6, 3, 2));
    }

    private static ReportInputs Inputs(ReadinessVerdict v, int meaningful)
    {
        var comp = Guid.NewGuid(); var crit = Guid.NewGuid(); var g = new GroupKey(comp, "K", InterviewForge.Domain.Enums.Level.Middle);
        var ev = new SnapshotEvidence(Guid.NewGuid(), 1, "Что такое индекс?", crit, 2, "знает B-tree", "partial", 0.5, 0.35,
            ["индексы B-tree"], [new FactualError("major", "ошибка")], "частично");
        var cov = new[] { new SnapshotCoverage(crit, true, false, true), new SnapshotCoverage(Guid.NewGuid(), true, false, false) };
        return new ReportInputs(Guid.NewGuid(), Guid.NewGuid(), "Middle", "coverage_reached", DateTimeOffset.UtcNow, 3, meaningful, false, "v1",
            [ev], [new GroupSummary(g, 0.35, 2, 1)], [new SnapshotConfidence(comp, "low", 1, 1, 1)], cov, [new SnapshotUnavailable(Guid.NewGuid(), 2)],
            new ReadinessResult(v, [new CriticalCompetencyOutcome(comp, "SQL", "insufficient_data")]));
    }

    [Fact]
    public void Snapshot_contains_required_blocks_and_no_overall_percent()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(ReportSnapshotBuilder.Build(Inputs(ReadinessVerdict.Inconclusive, 3)));
        var r = doc.RootElement;
        foreach (var k in new[] { "schema_version", "formula_version", "generated_at", "interview", "criterion_versions", "scores", "confidence", "grade_readiness",
                                  "evidence", "gaps", "factual_errors", "unchecked_criteria", "coverage", "unavailable_evaluations" })
            Assert.True(r.TryGetProperty(k, out _));
        Assert.False(r.TryGetProperty("overall_percent", out _));
        Assert.Equal("inconclusive", r.GetProperty("grade_readiness").GetProperty("level_verdict").GetString());
        Assert.Equal(1, r.GetProperty("unchecked_criteria").GetArrayLength());
        Assert.Equal(1, r.GetProperty("coverage").GetProperty("discrepancies").GetArrayLength());     // routing=false, final=true
        Assert.Equal(1, r.GetProperty("unavailable_evaluations").GetArrayLength());
        Assert.Equal(1, r.GetProperty("factual_errors").GetArrayLength());
    }

    [Fact]
    public void Fewer_than_three_meaningful_answers_has_null_level_verdict()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(ReportSnapshotBuilder.Build(Inputs(ReadinessVerdict.NoLevelVerdict, 2)));
        var gr = doc.RootElement.GetProperty("grade_readiness");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, gr.GetProperty("level_verdict").ValueKind);
        Assert.Equal("no_level_verdict", gr.GetProperty("verdict").GetString());
    }
}
