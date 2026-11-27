namespace InterviewForge.Domain.Entities;

public class EvaluationResult
{
    public Guid Id { get; set; }
    public Guid AnswerId { get; set; }
    public Guid CriterionId { get; set; }
    public Guid CriterionVersionId { get; set; }
    public string CoverageStatus { get; set; } = null!;
    public decimal? S { get; set; }
    public string FactualErrors { get; set; } = null!;
    public string EvidenceFragments { get; set; } = null!;
    public string? Explanation { get; set; }
    public string PromptVersion { get; set; } = null!;
    public string State { get; set; } = null!;
    public bool IsLate { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
