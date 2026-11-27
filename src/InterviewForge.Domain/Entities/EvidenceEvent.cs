namespace InterviewForge.Domain.Entities;

public class EvidenceEvent
{
    public long Id { get; set; }
    public Guid ResultId { get; set; }
    public string IdempotencyKey { get; set; } = null!;
    public Guid ProfileId { get; set; }
    public Guid InterviewId { get; set; }
    public Guid CriterionId { get; set; }
    public Guid CriterionVersionId { get; set; }
    public Guid CompetencyId { get; set; }
    public string Dimension { get; set; } = null!;
    public string Level { get; set; } = null!;
    public decimal SRaw { get; set; }
    public decimal SEff { get; set; }
    public decimal K { get; set; }
    public string CalculationVersion { get; set; } = null!;
    public string State { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
}
