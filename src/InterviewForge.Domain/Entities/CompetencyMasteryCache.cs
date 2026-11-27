namespace InterviewForge.Domain.Entities;

public class CompetencyMasteryCache
{
    public Guid ProfileId { get; set; }
    public Guid CompetencyId { get; set; }
    public string Dimension { get; set; } = null!;
    public string Level { get; set; } = null!;
    public double Alpha { get; set; }
    public double Beta { get; set; }
    public DateTimeOffset AsOf { get; set; }
    public long? LastAppliedEventId { get; set; }
    public string CalculationVersion { get; set; } = null!;
    public DateTimeOffset LastRecalculatedAt { get; set; }
    public int DistinctSessions { get; set; }
}
