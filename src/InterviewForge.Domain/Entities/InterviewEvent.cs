namespace InterviewForge.Domain.Entities;

public class InterviewEvent
{
    public Guid InterviewId { get; set; }
    public long Seq { get; set; }
    public string Type { get; set; } = null!;
    public string Payload { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
}
