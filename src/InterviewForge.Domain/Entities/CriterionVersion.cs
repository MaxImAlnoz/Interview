namespace InterviewForge.Domain.Entities;

public class CriterionVersion
{
    public Guid Id { get; set; }
    public Guid CriterionId { get; set; }
    public int Version { get; set; }
    public string Statement { get; set; } = null!;
    public decimal Weight { get; set; }
    public bool IsCritical { get; set; }
    public string TypicalErrors { get; set; } = null!;
    public string? FallbackQuestion { get; set; }
    public string Status { get; set; } = null!;
    public string ReviewStatus { get; set; } = null!;
    public string? GitCommit { get; set; }
    public string? ContentHash { get; set; }
}
