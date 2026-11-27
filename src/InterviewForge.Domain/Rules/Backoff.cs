namespace InterviewForge.Domain.Rules;

/// <summary>Экспоненциальный backoff с полным джиттером для повторных попыток задания (§11.6).</summary>
public static class Backoff
{
    /// <param name="attempt">номер неуспешной попытки, начиная с 1</param>
    /// <param name="random01">случайное число [0,1) — параметр ради детерминированных тестов</param>
    public static TimeSpan Delay(int attempt, double random01, double baseSeconds = 5, double maxSeconds = 300)
    {
        if (attempt < 1) throw new ArgumentOutOfRangeException(nameof(attempt));
        var ceiling = Math.Min(maxSeconds, baseSeconds * Math.Pow(2, attempt - 1));
        // «equal jitter»: половина фиксирована, половина случайна — задержка никогда не нулевая
        return TimeSpan.FromSeconds(ceiling / 2 + random01 * ceiling / 2);
    }
}
