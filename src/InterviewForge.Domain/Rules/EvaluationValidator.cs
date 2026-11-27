namespace InterviewForge.Domain.Rules;

/// <summary>Фактическая ошибка в ответе, привязанная к критерию (§8.4). severity: major | minor.</summary>
public record FactualError(string Severity, string Description);

/// <summary>Сырой результат AI по одному критерию (§8.5). Ничего не считается доверенным до прохождения EvaluationValidator.</summary>
public record CriterionEvaluation(Guid CriterionId, string CoverageStatus, decimal? S,
    IReadOnlyList<FactualError> FactualErrors, IReadOnlyList<string> Fragments, string? Explanation);

/// <summary>Результат после валидации: то, что можно сохранять в evaluation_result.</summary>
public record ValidatedEvaluation(Guid CriterionId, string CoverageStatus, decimal? S,
    IReadOnlyList<FactualError> FactualErrors, IReadOnlyList<string> Fragments, string? Explanation);

/// <summary>Диагностика валидации (пишется в evaluation_error, не прерывает обработку).</summary>
public record EvaluationDiagnostic(Guid CriterionId, string Code, string Details);

public record ValidationOutcome(IReadOnlyList<ValidatedEvaluation> Results, IReadOnlyList<EvaluationDiagnostic> Diagnostics);

/// <summary>Структурная ошибка ответа AI: ответ отклоняется целиком (фактическая ошибка попытки).</summary>
public class InvalidEvaluationException(string message) : Exception(message);

/// <summary>
/// Проверка ответа AI-оценщика backend-ом (ТЗ §8.5): структура, существование критерия, допустимость статуса и s,
/// наличие реального фрагмента в ответе после нормализации. AI не может подтвердить оценку несуществующим фрагментом.
/// </summary>
public static class EvaluationValidator
{
    public const int MaxExplanationLength = 2000;
    private static readonly HashSet<string> Statuses = ["revealed", "partial", "not_revealed", "skipped"];

    /// <param name="expected">Критерии хода (все обязаны присутствовать в ответе AI ровно по разу).</param>
    /// <param name="answerNormalized">Текст ответа, уже нормализованный (answer.text_normalized).</param>
    public static ValidationOutcome Validate(IReadOnlyCollection<Guid> expected, IReadOnlyList<CriterionEvaluation>? raw, string answerNormalized)
    {
        if (raw is null) throw new InvalidEvaluationException("Пустой ответ оценщика");
        var seen = new HashSet<Guid>();
        foreach (var r in raw)
        {
            if (!expected.Contains(r.CriterionId)) throw new InvalidEvaluationException($"Критерий {r.CriterionId} не относится к ходу");
            if (!seen.Add(r.CriterionId)) throw new InvalidEvaluationException($"Критерий {r.CriterionId} оценён дважды");
        }
        var missing = expected.Where(e => !seen.Contains(e)).ToList();
        if (missing.Count > 0) throw new InvalidEvaluationException($"Нет оценки для критериев: {string.Join(", ", missing)}");

        var results = new List<ValidatedEvaluation>();
        var diagnostics = new List<EvaluationDiagnostic>();
        foreach (var r in raw)
        {
            if (r.CoverageStatus is null || !Statuses.Contains(r.CoverageStatus))
                throw new InvalidEvaluationException($"Недопустимый статус '{r.CoverageStatus}' критерия {r.CriterionId}");

            string? explanation = r.Explanation?.Trim();
            if (explanation is { Length: > MaxExplanationLength }) explanation = explanation[..MaxExplanationLength];

            if (r.CoverageStatus == "skipped")
            {
                if (r.S is not null) throw new InvalidEvaluationException($"skipped не может иметь s (критерий {r.CriterionId})");
                results.Add(new ValidatedEvaluation(r.CriterionId, "skipped", null, [], [], explanation));   // пропуск: без Evidence (§8.2)
                continue;
            }

            if (r.S is null || (r.S != 0m && r.S != 0.5m && r.S != 1m))
                throw new InvalidEvaluationException($"s должно быть 0, 0.5 или 1 (критерий {r.CriterionId}, получено {r.S})");
            if (r.CoverageStatus == "not_revealed" && r.S != 0m)
                throw new InvalidEvaluationException($"not_revealed требует s=0 (критерий {r.CriterionId})");

            var errors = new List<FactualError>();
            foreach (var e in r.FactualErrors ?? [])
            {
                if (e.Severity is not ("major" or "minor")) throw new InvalidEvaluationException($"Недопустимая серьёзность ошибки '{e.Severity}'");
                if (string.IsNullOrWhiteSpace(e.Description)) throw new InvalidEvaluationException("Пустое описание фактической ошибки");
                errors.Add(new FactualError(e.Severity, e.Description.Trim()));
            }

            var valid = new List<string>();
            foreach (var f in r.Fragments ?? [])
            {
                var nf = f is null ? "" : TextNormalizer.Normalize(f);
                if (nf.Length > 0 && answerNormalized.Contains(nf, StringComparison.Ordinal)) valid.Add(nf);
                else diagnostics.Add(new EvaluationDiagnostic(r.CriterionId, "fragment_not_found", f ?? ""));
            }

            var status = r.CoverageStatus; var s = r.S;
            if (s > 0m && valid.Count == 0)
            {
                // Оценка без реального подтверждающего фрагмента не принимается: критерий переводится в нераскрытый статус (§8.5).
                status = "not_revealed"; s = 0m;
                diagnostics.Add(new EvaluationDiagnostic(r.CriterionId, "downgraded_no_valid_fragment", $"было s={r.S}, статус {r.CoverageStatus}"));
            }
            results.Add(new ValidatedEvaluation(r.CriterionId, status, s, errors, valid, explanation));
        }
        return new ValidationOutcome(results, diagnostics);
    }
}
