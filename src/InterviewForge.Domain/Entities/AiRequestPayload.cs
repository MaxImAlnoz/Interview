namespace InterviewForge.Domain.Entities;

public class AiRequestPayload
{
    public Guid RequestId { get; set; }
    public string Request { get; set; } = null!;
    public string? Response { get; set; }
}
