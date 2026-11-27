namespace InterviewForge.Domain.Enums;

public enum InterviewStatus { Active, Finishing, Completed, Failed }
public enum TurnStatus { Generating, AwaitingAnswer, Routing, Completed, Failed, Abandoned }
public enum JobStatus { Pending, Running, Succeeded, Dead }
public enum FinishReason { CoverageReached, MaxTurns, UserRequested, GenerationFailed, RoutingFailed, Idle }
public enum Level { Junior = 1, Middle = 2, Senior = 3 }
public enum Dimension { K, P, E, A }
public enum CoverageStatus { Revealed, Partial, NotRevealed, Skipped }

/// <summary>Преобразование enum &lt;-&gt; snake_case-строки, как хранится в БД (CHECK-значения DDL).</summary>
public static class DbEnum
{
    public static string ToDb<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(name[i]));
        }
        return sb.ToString();
    }

    public static T FromDb<T>(string value) where T : struct, Enum
    {
        foreach (var v in Enum.GetValues<T>())
            if (ToDb(v) == value) return v;
        throw new ArgumentException($"Недопустимое значение '{value}' для {typeof(T).Name}");
    }
}
