namespace InterviewForge.Domain.Rules;

public class InvalidTransitionException : InvalidOperationException
{
    public InvalidTransitionException(string entity, string from, string to)
        : base($"{entity}: переход {from} → {to} недопустим") { }

    public InvalidTransitionException(string message) : base(message) { }
}
