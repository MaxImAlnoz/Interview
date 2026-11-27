namespace InterviewForge.Domain.Entities;

public class TestProfile
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public string Role { get; set; } = null!;
    public string TargetLevel { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
}
