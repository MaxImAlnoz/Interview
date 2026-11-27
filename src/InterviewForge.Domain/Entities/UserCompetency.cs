namespace InterviewForge.Domain.Entities;

public class UserCompetency
{
    public Guid ProfileId { get; set; }
    public Guid CompetencyId { get; set; }
    public string Summary { get; set; } = null!;
    public DateTimeOffset UpdatedAt { get; set; }
}
