namespace InterviewForge.Domain.Entities;

public class Answer
{
    public Guid Id { get; set; }
    public Guid InterviewId { get; set; }
    public Guid TurnId { get; set; }
    public Guid ClientMessageId { get; set; }
    public string Text { get; set; } = null!;
    public string TextNormalized { get; set; } = null!;
    public DateTimeOffset AcceptedAt { get; set; }
}
