namespace InterviewForge.Domain.Entities;

public class InterviewCriterionCoverage
{
    public Guid InterviewId { get; set; }
    public Guid CriterionId { get; set; }
    public Guid CriterionVersionId { get; set; }
    public bool Required { get; set; }
    public int FollowupsUsed { get; set; }
    public bool RoutingCovered { get; set; }
    public bool? FinalCovered { get; set; }
}
