namespace InterviewForge.Domain.Entities;

public class AiRequestLog
{
    public Guid Id { get; set; }
    public Guid? JobId { get; set; }
    public Guid? InterviewId { get; set; }
    public string Purpose { get; set; } = null!;
    public string Provider { get; set; } = null!;
    public string Model { get; set; } = null!;
    public string PromptVersion { get; set; } = null!;
    public string Status { get; set; } = null!;
    public int? TokensInput { get; set; }
    public int? TokensOutput { get; set; }
    public decimal? Cost { get; set; }
    public int? DurationMs { get; set; }
    public string? ErrorCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
