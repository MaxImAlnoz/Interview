namespace InterviewForge.Domain.Entities;

public class Turn
{
    public Guid Id { get; set; }
    public Guid InterviewId { get; set; }
    public int Seq { get; set; }
    public string Status { get; set; } = null!;
    public Guid? CriterionId { get; set; }
    public string? Action { get; set; }
    public string? QuestionText { get; set; }
    public string? QuestionSource { get; set; }
    public string? PlanningSnapshot { get; set; }
    public bool RoutingSkipped { get; set; }
    public bool? RoutingCovered { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
