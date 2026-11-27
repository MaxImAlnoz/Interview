namespace InterviewForge.Domain.Entities;

public class CriterionReview
{
    public Guid Id { get; set; }
    public Guid CriterionVersionId { get; set; }
    public Guid? ReviewerUserId { get; set; }
    public string Reviewer { get; set; } = null!;
    public string Verdict { get; set; } = null!;
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
