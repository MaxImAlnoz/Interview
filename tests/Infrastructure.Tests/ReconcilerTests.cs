using InterviewForge.Infrastructure.Worker;

namespace InterviewForge.Infrastructure.Tests;

public sealed class ReconcilerTests
{
    [Fact]
    public void MissingRouteRecovery_UsesAcceptedAnswerAndStableDedupeKey()
    {
        var sql = Reconciler.Sql.CreateMissingRoute;
        Assert.Contains("t.status='routing'", sql);
        Assert.Contains("NOT t.routing_skipped", sql);
        Assert.Contains("JOIN answer a ON a.turn_id=t.id", sql);
        Assert.Contains("i.status='active'", sql);
        Assert.Contains("route_answer:'||a.id::text", sql);
        Assert.Contains("ON CONFLICT(dedupe_key) DO NOTHING", sql);
        Assert.DoesNotContain("INSERT INTO turn", sql);
    }

    [Fact]
    public void MissingTurnRecovery_ExcludesRoutingAndExistingJobs()
    {
        var sql = Reconciler.Sql.GenerateMissingTurn;
        Assert.Contains("t.status IN ('generating','awaiting_answer','routing')", sql);
        Assert.Contains("j.job_type IN ('generate_turn','route_answer')", sql);
        Assert.Contains("j.status IN ('pending','running')", sql);
        Assert.Contains("ON CONFLICT(dedupe_key) DO NOTHING", sql);
    }

    [Fact]
    public void IdleRecovery_RequiresAnAwaitingAnswerTurn()
    {
        var sql = Reconciler.Sql.IdleCandidates;
        Assert.Contains("i.status='active'", sql);
        Assert.Contains("t.status='awaiting_answer'", sql);
        Assert.Contains("i.last_activity_at < now()", sql);
        Assert.DoesNotContain("EXISTS (SELECT 1 FROM answer", sql);
    }

    [Fact]
    public void Missing_report_recovery_uses_each_pending_version_contract()
    {
        var sql = Reconciler.Sql.CreateMissingReports;
        Assert.Contains("r.report_version", sql);
        Assert.Contains("jsonb_build_object('reportVersion',report_version)", sql);
        Assert.Contains("'build_report:'||interview_id::text||':'||report_version::text", sql);
        Assert.Contains("j.status IN ('pending','running')", sql);
    }

    [Fact]
    public void Grade_readiness_critical_competencies_do_not_depend_on_fitted_coverage_rows()
    {
        var sql = FinalizeJobsSql.CriticalCompetencies;
        Assert.Contains("comp.is_critical", sql);
        Assert.Contains("FROM interview i", sql);
        Assert.Contains("comp.is_critical", sql);
        Assert.Contains("criterion_role", sql);
        Assert.Contains("criterion_technology", sql);
        Assert.DoesNotContain("interview_criterion_coverage", sql);
    }

    [Fact]
    public void Weak_history_pool_matches_profile_dimension_level_and_decays_evidence()
    {
        var sql = TurnJobsSql.Candidates;
        Assert.Contains("mc.competency_id=cr.competency_id", sql);
        Assert.Contains("mc.dimension=cr.dimension", sql);
        Assert.Contains("mc.level=cr.level", sql);
        Assert.Contains("mc.profile_id=tg.profile_id", sql);
        Assert.Contains("now()-mc.as_of", sql);
        Assert.Contains("half_life_days", sql);
        Assert.Contains("prior_alpha", sql);
        Assert.Contains("prior_beta", sql);
    }

    [Fact]
    public void Finalization_uses_persisted_scoring_parameters_with_legacy_fallback()
    {
        var fallback = new InterviewForge.Domain.Rules.ScoringParams();
        var persisted = FinalizeInterviewHandler.ReadScoringSnapshot(
            """{"scoring":{"penalty_major":0.2,"prior_alpha":2.0,"interval_percent":90.0}}""", fallback);
        Assert.Equal(0.2, persisted.PenaltyMajor);
        Assert.Equal(2.0, persisted.PriorAlpha);
        Assert.Equal(90.0, persisted.IntervalPercent);
        Assert.Equal(fallback.PenaltyMinor, persisted.PenaltyMinor);
        Assert.Equal(fallback.PenaltyMajor, FinalizeInterviewHandler.ReadScoringSnapshot("{}", fallback).PenaltyMajor);
    }

    [Fact]
    public void FinalizeRecovery_IsBoundedAndMarksExhaustionHandled()
    {
        Assert.Contains("recovery_count < @maxRecovery", Reconciler.Sql.RecoverDeadFinalize);
        Assert.Contains("recovery_count=recovery_count+1", Reconciler.Sql.RecoverDeadFinalize);
        Assert.Contains("recovery_count >= @maxRecovery", Reconciler.Sql.FailExhaustedFinalize);
        Assert.Contains("failure_reason='finalize_exhausted'", Reconciler.Sql.FailExhaustedFinalize);
        Assert.Contains("alert.finalize_exhausted", Reconciler.Sql.FailExhaustedFinalize);
        Assert.Contains("handled_at=now()", Reconciler.Sql.FailExhaustedFinalize);
    }

    [Fact]
    public void Options_RejectInvalidRouteRetryLimit()
    {
        var options = new ReconcilerOptions(TimeSpan.FromSeconds(5), TimeSpan.FromHours(24), 5, 0, 5, 3);
        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
    }
}
