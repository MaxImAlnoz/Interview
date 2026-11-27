using InterviewForge.Domain.Rules;
using Xunit;

namespace Domain.Tests;

public class EvaluationValidatorTests
{
    private static readonly Guid C1 = Guid.NewGuid(), C2 = Guid.NewGuid();
    private const string Answer = "Я использую кэш Redis и индексы B-tree для ускорения выборки";

    private static CriterionEvaluation Ev(Guid c, string status, decimal? s, string[]? frags = null, FactualError[]? errs = null)
        => new(c, status, s, errs ?? [], frags ?? [], "объяснение");

    private static ValidationOutcome Run(IReadOnlyList<CriterionEvaluation> raw, params Guid[] expected)
        => EvaluationValidator.Validate(expected, raw, TextNormalizer.Normalize(Answer));

    [Fact]
    public void Valid_result_with_real_fragment_is_accepted()
    {
        var o = Run([Ev(C1, "revealed", 1m, ["кэш Redis"])], C1);
        Assert.Single(o.Results);
        Assert.Equal(1m, o.Results[0].S);
        Assert.Empty(o.Diagnostics);
    }

    [Fact]
    public void Fragment_is_matched_after_normalization()
    {
        var o = Run([Ev(C1, "revealed", 1m, ["  кэш   Redis \r\n"])], C1);
        Assert.Equal("кэш Redis", o.Results[0].Fragments[0]);
    }

    [Fact]
    public void Invented_fragment_downgrades_to_not_revealed_with_diagnostics()
    {
        var o = Run([Ev(C1, "revealed", 1m, ["шардирование по хэшу"])], C1);
        Assert.Equal("not_revealed", o.Results[0].CoverageStatus);
        Assert.Equal(0m, o.Results[0].S);
        Assert.Empty(o.Results[0].Fragments);
        Assert.Contains(o.Diagnostics, d => d.Code == "fragment_not_found");
        Assert.Contains(o.Diagnostics, d => d.Code == "downgraded_no_valid_fragment");
    }

    [Fact]
    public void Partly_invented_fragments_keep_the_real_ones()
    {
        var o = Run([Ev(C1, "partial", 0.5m, ["индексы B-tree", "выдумка"])], C1);
        Assert.Equal("partial", o.Results[0].CoverageStatus);
        Assert.Single(o.Results[0].Fragments);
        Assert.Single(o.Diagnostics);
    }

    [Fact]
    public void Skipped_has_no_score_and_no_evidence_data()
    {
        var o = Run([Ev(C1, "skipped", null, ["кэш Redis"], [new FactualError("major", "x")])], C1);
        Assert.Null(o.Results[0].S);
        Assert.Empty(o.Results[0].Fragments);
        Assert.Empty(o.Results[0].FactualErrors);
    }

    [Fact]
    public void Structural_violations_reject_the_whole_response()
    {
        Assert.Throws<InvalidEvaluationException>(() => Run([Ev(C1, "skipped", 0m)], C1));                       // skipped со значением s
        Assert.Throws<InvalidEvaluationException>(() => Run([Ev(C1, "revealed", 0.7m, ["кэш Redis"])], C1));     // s вне {0,0.5,1}
        Assert.Throws<InvalidEvaluationException>(() => Run([Ev(C1, "revealed", null, ["кэш Redis"])], C1));     // нет s
        Assert.Throws<InvalidEvaluationException>(() => Run([Ev(C1, "not_revealed", 0.5m)], C1));                // not_revealed с s>0
        Assert.Throws<InvalidEvaluationException>(() => Run([Ev(C1, "great", 1m, ["кэш Redis"])], C1));          // неизвестный статус
        Assert.Throws<InvalidEvaluationException>(() => Run([Ev(C1, "revealed", 1m, ["кэш Redis"], [new FactualError("critical", "x")])], C1));
        Assert.Throws<InvalidEvaluationException>(() => Run([Ev(C1, "revealed", 1m, ["кэш Redis"], [new FactualError("minor", " ")])], C1));
    }

    [Fact]
    public void Criteria_set_must_match_exactly()
    {
        Assert.Throws<InvalidEvaluationException>(() => Run([Ev(C1, "not_revealed", 0m)], C1, C2));                               // нет C2
        Assert.Throws<InvalidEvaluationException>(() => Run([Ev(C1, "not_revealed", 0m), Ev(C1, "not_revealed", 0m)], C1));       // дубль
        Assert.Throws<InvalidEvaluationException>(() => Run([Ev(C1, "not_revealed", 0m), Ev(C2, "not_revealed", 0m)], C1));       // лишний критерий
        Assert.Throws<InvalidEvaluationException>(() => EvaluationValidator.Validate([C1], null, Answer));
    }

    [Fact]
    public void Factual_errors_are_kept_and_long_explanation_is_truncated()
    {
        var long_ = new string('x', 5000);
        var o = Run([new CriterionEvaluation(C1, "revealed", 1m, [new FactualError("major", " неверно ")], ["кэш Redis"], long_)], C1);
        Assert.Equal("неверно", o.Results[0].FactualErrors[0].Description);
        Assert.Equal(EvaluationValidator.MaxExplanationLength, o.Results[0].Explanation!.Length);
    }
}
