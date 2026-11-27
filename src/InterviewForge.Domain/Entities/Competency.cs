namespace InterviewForge.Domain.Entities;

public class Competency
{
    public Guid Id { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public bool IsCritical { get; set; }
}
