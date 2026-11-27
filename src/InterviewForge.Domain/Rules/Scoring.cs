using InterviewForge.Domain.Enums;

namespace InterviewForge.Domain.Rules;

public record ScoringParams(
    double PenaltyMajor = 0.15,
    double PenaltyMinor = 0.05,
    double PenaltyCap = 0.30,
    double KBase = 1.0,
    double NCap = 3,
    double HalfLifeDays = 90,
    double PriorAlpha = 1.0,   // α₀, β₀: в ТЗ не заданы — стартовое допущение (равномерный prior)
    double PriorBeta = 1.0,
    double LevelConfirmLowerBound = 0.65,
    double IntervalPercent = 80);

public readonly record struct WeightedScore(double Weight, double SEff);

/// <summary>Вклад одного доказательства: S_i (s_eff), k_i и момент получения.</summary>
public readonly record struct EvidenceItem(double SEff, double K, DateTimeOffset At);

public static class Scoring
{
    /// <summary>s ∈ {0, 0.5, 1}; s_eff = max(0, s − min(0.15·major + 0.05·minor, 0.30)) (P12).</summary>
    public static double SEff(double s, int major, int minor, ScoringParams p)
    {
        if (s != 0 && s != 0.5 && s != 1) throw new ArgumentOutOfRangeException(nameof(s), "s ∈ {0, 0.5, 1}");
        if (major < 0 || minor < 0) throw new ArgumentOutOfRangeException(nameof(major));
        var penalty = Math.Min(p.PenaltyMajor * major + p.PenaltyMinor * minor, p.PenaltyCap);
        return Math.Max(0, s - penalty);
    }

    /// <summary>S = Σ(w·s_eff) / Σw. Пропущенные критерии (skipped) в список не передаются.</summary>
    public static double GroupScore(IReadOnlyCollection<WeightedScore> items)
    {
        if (items.Count == 0) throw new ArgumentException("Пустая группа", nameof(items));
        double sw = 0, sum = 0;
        foreach (var it in items)
        {
            if (it.Weight <= 0) throw new ArgumentOutOfRangeException(nameof(items), "weight > 0");
            sw += it.Weight; sum += it.Weight * it.SEff;
        }
        return sum / sw;
    }

    public static int Grade(double s) => (int)Math.Round(1 + 4 * s, MidpointRounding.AwayFromZero);

    /// <summary>k_i = k_base / max(1, n_group / n_cap); n_group — число различных критериев группы в интервью (P6).</summary>
    public static double K(int nGroup, ScoringParams p)
    {
        if (nGroup < 0) throw new ArgumentOutOfRangeException(nameof(nGroup));
        return p.KBase / Math.Max(1.0, nGroup / p.NCap);
    }

    /// <summary>λ такое, что λ^halfLife = 0.5.</summary>
    public static double Lambda(ScoringParams p) => Math.Pow(0.5, 1.0 / p.HalfLifeDays);

    /// <summary>w_t = λ^Δt, Δt в днях (не меньше 0).</summary>
    public static double TimeWeight(DateTimeOffset at, DateTimeOffset now, ScoringParams p)
    {
        var days = Math.Max(0, (now - at).TotalDays);
        return Math.Pow(Lambda(p), days);
    }

    /// <summary>α = α₀ + Σ w_t·k·S; β = β₀ + Σ w_t·k·(1−S). Prior не затухает.</summary>
    public static (double Alpha, double Beta) Beta(IEnumerable<EvidenceItem> evidence, DateTimeOffset now, ScoringParams p)
    {
        double a = p.PriorAlpha, b = p.PriorBeta;
        foreach (var e in evidence)
        {
            var w = TimeWeight(e.At, now, p) * e.K;
            a += w * e.SEff;
            b += w * (1 - e.SEff);
        }
        return (a, b);
    }

    /// <summary>Чтение кэша: затухают только накопленные A, B после as_of (prior не затухает).</summary>
    public static (double Alpha, double Beta) DecayCached(double alpha, double beta, DateTimeOffset asOf, DateTimeOffset now, ScoringParams p)
    {
        var f = TimeWeight(asOf, now, p);
        return (p.PriorAlpha + (alpha - p.PriorAlpha) * f, p.PriorBeta + (beta - p.PriorBeta) * f);
    }

    /// <summary>Нижняя граница центрального интервала (например 80% → квантиль 0.10) Beta(α, β).</summary>
    public static double LowerBound(double alpha, double beta, double intervalPercent)
        => BetaMath.Quantile((1 - intervalPercent / 100.0) / 2.0, alpha, beta);

    /// <summary>Верхняя граница центрального интервала Beta(α, β).</summary>
    public static double UpperBound(double alpha, double beta, double intervalPercent)
        => BetaMath.Quantile(1 - (1 - intervalPercent / 100.0) / 2.0, alpha, beta);

    /// <summary>Уровень L подтверждён, если нижняя граница ≥ порога на L и на всех нижних уровнях (§9.8).</summary>
    public static bool IsLevelConfirmed(Level level, IReadOnlyDictionary<Level, (double Alpha, double Beta)> byLevel, ScoringParams p)
    {
        for (var l = Level.Junior; l <= level; l++)
        {
            if (!byLevel.TryGetValue(l, out var ab)) return false; // недостаток данных ≠ подтверждение
            if (LowerBound(ab.Alpha, ab.Beta, p.IntervalPercent) < p.LevelConfirmLowerBound) return false;
        }
        return true;
    }
}

/// <summary>Регуляризованная неполная бета-функция и квантиль (без внешних пакетов).</summary>
public static class BetaMath
{
    public static double Cdf(double x, double a, double b)
    {
        if (a <= 0 || b <= 0) throw new ArgumentOutOfRangeException(nameof(a));
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        var lbeta = LogGamma(a + b) - LogGamma(a) - LogGamma(b);
        var front = Math.Exp(lbeta + a * Math.Log(x) + b * Math.Log(1 - x));
        return x < (a + 1) / (a + b + 2)
            ? front * Cf(x, a, b) / a
            : 1 - front * Cf(1 - x, b, a) / b;
    }

    public static double Quantile(double q, double a, double b)
    {
        if (q < 0 || q > 1) throw new ArgumentOutOfRangeException(nameof(q));
        double lo = 0, hi = 1;
        for (int i = 0; i < 100; i++)
        {
            var mid = (lo + hi) / 2;
            if (Cdf(mid, a, b) < q) lo = mid; else hi = mid;
        }
        return (lo + hi) / 2;
    }

    // Непрерывная дробь Лентца (Numerical Recipes betacf)
    private static double Cf(double x, double a, double b)
    {
        const double tiny = 1e-30;
        double qab = a + b, qap = a + 1, qam = a - 1;
        double c = 1, d = 1 - qab * x / qap;
        if (Math.Abs(d) < tiny) d = tiny;
        d = 1 / d;
        double h = d;
        for (int m = 1; m <= 300; m++)
        {
            int m2 = 2 * m;
            double aa = m * (b - m) * x / ((qam + m2) * (a + m2));
            d = 1 + aa * d; if (Math.Abs(d) < tiny) d = tiny;
            c = 1 + aa / c; if (Math.Abs(c) < tiny) c = tiny;
            d = 1 / d; h *= d * c;
            aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2));
            d = 1 + aa * d; if (Math.Abs(d) < tiny) d = tiny;
            c = 1 + aa / c; if (Math.Abs(c) < tiny) c = tiny;
            d = 1 / d;
            double del = d * c; h *= del;
            if (Math.Abs(del - 1) < 3e-12) break;
        }
        return h;
    }

    private static double LogGamma(double x)
    {
        double[] g = { 76.18009172947146, -86.50532032941677, 24.01409824083091,
                       -1.231739572450155, 0.1208650973866179e-2, -0.5395239384953e-5 };
        double y = x, tmp = x + 5.5;
        tmp -= (x + 0.5) * Math.Log(tmp);
        double ser = 1.000000000190015;
        foreach (var c in g) ser += c / ++y;
        return -tmp + Math.Log(2.5066282746310005 * ser / x);
    }
}
