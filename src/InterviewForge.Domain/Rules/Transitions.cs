using InterviewForge.Domain.Entities;
using InterviewForge.Domain.Enums;

namespace InterviewForge.Domain.Rules;

/// <summary>Проверяемые переходы состояний (ТЗ v1.2 §3 + патч v1.3 P5, P1).</summary>
public static class InterviewTransitions
{
    public static bool IsAllowed(InterviewStatus from, InterviewStatus to) => (from, to) switch
    {
        (InterviewStatus.Active, InterviewStatus.Finishing) => true,
        (InterviewStatus.Active, InterviewStatus.Failed) => true,
        (InterviewStatus.Finishing, InterviewStatus.Completed) => true,
        (InterviewStatus.Finishing, InterviewStatus.Failed) => true, // P5
        _ => false
    };

    /// <summary>active → finishing. Причина задаётся один раз и не меняется.</summary>
    public static void EnterFinishing(Interview i, FinishReason reason, DateTimeOffset now, TimeSpan finalizeDeadline)
    {
        var from = DbEnum.FromDb<InterviewStatus>(i.Status);
        if (!IsAllowed(from, InterviewStatus.Finishing))
            throw new InvalidTransitionException("interview", i.Status, "finishing");
        if (i.FinishReason != null)
            throw new InvalidTransitionException("interview: finish_reason уже задана и не меняется");
        i.Status = "finishing";
        i.FinishReason = DbEnum.ToDb(reason);
        i.FinishingSince = now;
        i.FinalizeDeadlineAt = now + finalizeDeadline;
    }

    public static void Complete(Interview i, DateTimeOffset now)
    {
        Guard(i, InterviewStatus.Completed);
        i.Status = "completed";
        i.CompletedAt = now;
    }

    public static void Fail(Interview i, string failureReason)
    {
        if (string.IsNullOrWhiteSpace(failureReason))
            throw new ArgumentException("failure_reason обязателен", nameof(failureReason));
        Guard(i, InterviewStatus.Failed);
        i.Status = "failed";
        i.FailureReason = failureReason;
    }

    private static void Guard(Interview i, InterviewStatus to)
    {
        var from = DbEnum.FromDb<InterviewStatus>(i.Status);
        if (!IsAllowed(from, to))
            throw new InvalidTransitionException("interview", i.Status, DbEnum.ToDb(to));
    }
}

public static class TurnTransitions
{
    public static bool IsAllowed(TurnStatus from, TurnStatus to) => (from, to) switch
    {
        (TurnStatus.Generating, TurnStatus.AwaitingAnswer) => true,
        (TurnStatus.Generating, TurnStatus.Failed) => true,
        (TurnStatus.Generating, TurnStatus.Abandoned) => true,
        (TurnStatus.AwaitingAnswer, TurnStatus.Routing) => true,
        (TurnStatus.AwaitingAnswer, TurnStatus.Abandoned) => true,
        (TurnStatus.Routing, TurnStatus.Completed) => true,
        // routing → abandoned запрещён: в routing уже есть принятый ответ
        _ => false
    };

    /// <param name="hasAcceptedAnswer">есть ли принятый ответ у хода</param>
    public static void Move(Turn t, TurnStatus to, bool hasAcceptedAnswer)
    {
        var from = DbEnum.FromDb<TurnStatus>(t.Status);
        if (!IsAllowed(from, to))
            throw new InvalidTransitionException("turn", t.Status, DbEnum.ToDb(to));
        if (to == TurnStatus.Abandoned && hasAcceptedAnswer)
            throw new InvalidTransitionException("turn: abandoned допустим только для хода без принятого ответа");
        if (to == TurnStatus.AwaitingAnswer && string.IsNullOrEmpty(t.QuestionText))
            throw new InvalidTransitionException("turn: awaiting_answer требует сохранённого вопроса");
        if (to == TurnStatus.Routing && !hasAcceptedAnswer)
            throw new InvalidTransitionException("turn: routing требует принятого ответа");
        t.Status = DbEnum.ToDb(to);
    }

    /// <summary>enterFinishing, шаг 9 (P4): ход с принятым ответом и не completed → completed + routing_skipped.</summary>
    public static void CompleteSkippingRouting(Turn t)
    {
        var from = DbEnum.FromDb<TurnStatus>(t.Status);
        if (from == TurnStatus.Completed) return;
        if (from != TurnStatus.Routing)
            throw new InvalidTransitionException("turn", t.Status, "completed");
        t.Status = "completed";
        t.RoutingSkipped = true;
    }
}

public static class JobTransitions
{
    public static bool IsAllowed(JobStatus from, JobStatus to) => (from, to) switch
    {
        (JobStatus.Pending, JobStatus.Running) => true,
        (JobStatus.Running, JobStatus.Pending) => true,   // retry / defer
        (JobStatus.Running, JobStatus.Succeeded) => true,
        (JobStatus.Running, JobStatus.Dead) => true,      // в т.ч. просроченный running (P3)
        _ => false
    };

    public static void Move(BackgroundJob j, JobStatus to)
    {
        var from = DbEnum.FromDb<JobStatus>(j.Status);
        if (!IsAllowed(from, to))
            throw new InvalidTransitionException("job", j.Status, DbEnum.ToDb(to));
        j.Status = DbEnum.ToDb(to);
    }
}
