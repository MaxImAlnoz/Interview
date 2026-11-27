namespace InterviewForge.Domain.Entities;

public class EvaluationError
{
    public Guid Id { get; set; }
    public Guid AnswerId { get; set; }
    public Guid? JobId { get; set; }
    public int Attempt { get; set; }
    public string Code { get; set; } = null!;
    public string? Details { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
