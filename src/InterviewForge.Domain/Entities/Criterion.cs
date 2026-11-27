namespace InterviewForge.Domain.Entities;

public class Criterion
{
    public Guid Id { get; set; }
    public Guid CompetencyId { get; set; }
    public string Level { get; set; } = null!;
    public string Dimension { get; set; } = null!;
    public string? BundleGroup { get; set; }
}
