using InterviewForge.Domain.Entities;
using InterviewForge.Domain.Enums;
using InterviewForge.Domain.Rules;
using Xunit;

namespace Domain.Tests;

public class TransitionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Interview_allowed_matrix_is_exact()
    {
        var allowed = new HashSet<(InterviewStatus, InterviewStatus)>
        {
            (InterviewStatus.Active, InterviewStatus.Finishing),
            (InterviewStatus.Active, InterviewStatus.Failed),
            (InterviewStatus.Finishing, InterviewStatus.Completed),
            (InterviewStatus.Finishing, InterviewStatus.Failed),
        };
        foreach (var f in Enum.GetValues<InterviewStatus>())
            foreach (var t in Enum.GetValues<InterviewStatus>())
                Assert.Equal(allowed.Contains((f, t)), InterviewTransitions.IsAllowed(f, t));
    }

    [Fact]
    public void EnterFinishing_sets_reason_and_deadline_once()
    {
        var i = new Interview { Status = "active" };
        InterviewTransitions.EnterFinishing(i, FinishReason.MaxTurns, Now, TimeSpan.FromMinutes(15));
        Assert.Equal("finishing", i.Status);
        Assert.Equal("max_turns", i.FinishReason);
        Assert.Equal(Now.AddMinutes(15), i.FinalizeDeadlineAt);
        Assert.Throws<InvalidTransitionException>(() =>
            InterviewTransitions.EnterFinishing(i, FinishReason.Idle, Now, TimeSpan.FromMinutes(15)));
        Assert.Equal("max_turns", i.FinishReason);
    }

    [Fact]
    public void Finishing_can_fail_but_completed_cannot()
    {
        var i = new Interview { Status = "active" };
        InterviewTransitions.EnterFinishing(i, FinishReason.UserRequested, Now, TimeSpan.FromMinutes(15));
        InterviewTransitions.Fail(i, "finalize_exhausted");
        Assert.Equal("failed", i.Status);

        var c = new Interview { Status = "completed" };
        Assert.Throws<InvalidTransitionException>(() => InterviewTransitions.Fail(c, "x"));
        Assert.Throws<InvalidTransitionException>(() => InterviewTransitions.Complete(c, Now));
    }

    [Fact]
    public void Active_cannot_complete_directly()
    {
        var i = new Interview { Status = "active" };
        Assert.Throws<InvalidTransitionException>(() => InterviewTransitions.Complete(i, Now));
    }

    [Fact]
    public void Turn_routing_to_abandoned_is_forbidden()
    {
        var t = new Turn { Status = "routing", QuestionText = "q" };
        Assert.Throws<InvalidTransitionException>(() => TurnTransitions.Move(t, TurnStatus.Abandoned, true));
        Assert.Equal("routing", t.Status);
    }

    [Fact]
    public void Turn_abandoned_requires_no_answer()
    {
        var t = new Turn { Status = "awaiting_answer", QuestionText = "q" };
        Assert.Throws<InvalidTransitionException>(() => TurnTransitions.Move(t, TurnStatus.Abandoned, true));
        TurnTransitions.Move(t, TurnStatus.Abandoned, false);
        Assert.Equal("abandoned", t.Status);
    }

    [Fact]
    public void Turn_awaiting_answer_requires_question_and_routing_requires_answer()
    {
        var g = new Turn { Status = "generating" };
        Assert.Throws<InvalidTransitionException>(() => TurnTransitions.Move(g, TurnStatus.AwaitingAnswer, false));
        g.QuestionText = "q";
        TurnTransitions.Move(g, TurnStatus.AwaitingAnswer, false);
        Assert.Throws<InvalidTransitionException>(() => TurnTransitions.Move(g, TurnStatus.Routing, false));
        TurnTransitions.Move(g, TurnStatus.Routing, true);
        TurnTransitions.Move(g, TurnStatus.Completed, true);
        Assert.Equal("completed", g.Status);
    }

    [Fact]
    public void Turn_terminal_states_have_no_exits()
    {
        foreach (var s in new[] { TurnStatus.Completed, TurnStatus.Failed, TurnStatus.Abandoned })
            foreach (var to in Enum.GetValues<TurnStatus>())
                Assert.False(TurnTransitions.IsAllowed(s, to));
    }

    [Fact]
    public void CompleteSkippingRouting_marks_flag_and_is_idempotent_for_completed()
    {
        var t = new Turn { Status = "routing" };
        TurnTransitions.CompleteSkippingRouting(t);
        Assert.Equal("completed", t.Status);
        Assert.True(t.RoutingSkipped);
        TurnTransitions.CompleteSkippingRouting(t);
        var a = new Turn { Status = "awaiting_answer" };
        Assert.Throws<InvalidTransitionException>(() => TurnTransitions.CompleteSkippingRouting(a));
    }

    [Fact]
    public void Job_allowed_matrix_is_exact()
    {
        var allowed = new HashSet<(JobStatus, JobStatus)>
        {
            (JobStatus.Pending, JobStatus.Running),
            (JobStatus.Running, JobStatus.Pending),
            (JobStatus.Running, JobStatus.Succeeded),
            (JobStatus.Running, JobStatus.Dead),
        };
        foreach (var f in Enum.GetValues<JobStatus>())
            foreach (var t in Enum.GetValues<JobStatus>())
                Assert.Equal(allowed.Contains((f, t)), JobTransitions.IsAllowed(f, t));
    }

    [Fact]
    public void Job_succeeded_and_dead_are_terminal()
    {
        var j = new BackgroundJob { Status = "dead" };
        Assert.Throws<InvalidTransitionException>(() => JobTransitions.Move(j, JobStatus.Pending));
    }

    [Fact]
    public void DbEnum_roundtrip_matches_ddl_values()
    {
        Assert.Equal("routing_failed", DbEnum.ToDb(FinishReason.RoutingFailed));
        Assert.Equal("awaiting_answer", DbEnum.ToDb(TurnStatus.AwaitingAnswer));
        foreach (var v in Enum.GetValues<FinishReason>())
            Assert.Equal(v, DbEnum.FromDb<FinishReason>(DbEnum.ToDb(v)));
        Assert.Throws<ArgumentException>(() => DbEnum.FromDb<TurnStatus>("nope"));
    }
}
