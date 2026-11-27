namespace InterviewForge.Domain.Entities;

public class RoutingAssessment
{
    public Guid Id { get; set; }
    public Guid AnswerId { get; set; }
    public string Result { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
}
