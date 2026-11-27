namespace InterviewForge.Domain.Entities;

public class InterviewReport
{
    public Guid InterviewId { get; set; }
    public int ReportVersion { get; set; }
    public string Snapshot { get; set; } = null!;
    public string? Narrative { get; set; }
    public string NarrativeStatus { get; set; } = null!;
    public string? NarrativeError { get; set; }
    public DateTimeOffset DeterministicReadyAt { get; set; }
    public DateTimeOffset? NarrativeReadyAt { get; set; }
}
