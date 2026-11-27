namespace InterviewForge.Domain.Entities;

public class BackgroundJob
{
    public Guid Id { get; set; }
    public string JobType { get; set; } = null!;
    public Guid? InterviewId { get; set; }
    public string Payload { get; set; } = null!;
    public string Status { get; set; } = null!;
    public string DedupeKey { get; set; } = null!;
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
    public int DeferCount { get; set; }
    public int RecoveryCount { get; set; }
    public DateTimeOffset RunAfter { get; set; }
    public string? LockedBy { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public long LeaseToken { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? HandledAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
