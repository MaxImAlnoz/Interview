namespace InterviewForge.Domain.Entities;

public class Interview
{
    public Guid Id { get; set; }
    public Guid ProfileId { get; set; }
    public Guid ClientRequestId { get; set; }
    public byte[]? AccessTokenHash { get; set; }
    public string Status { get; set; } = null!;
    public string? FinishReason { get; set; }
    public string? FailureReason { get; set; }
    public string ProfileSnapshot { get; set; } = null!;
    public string ConfigSnapshot { get; set; } = null!;
    public DateTimeOffset LastActivityAt { get; set; }
    public long LastEventSeq { get; set; }
    public DateTimeOffset? FinishingSince { get; set; }
    public DateTimeOffset? FinalizeDeadlineAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
