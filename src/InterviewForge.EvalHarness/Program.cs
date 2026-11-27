using System.Net.Http;
using System.Text.Json;
using InterviewForge.Application.Ai;
using InterviewForge.Domain.Rules;
using InterviewForge.Infrastructure.Ai;

var parsed = HarnessOptions.Parse(args);
if (parsed.ShowHelp)
{
    Console.WriteLine("Usage:\n  dotnet run --project src/InterviewForge.EvalHarness -- validate <golden-set.jsonl>\n  dotnet run --project src/InterviewForge.EvalHarness -- evaluate <golden-set.jsonl> [--split dev|held-out] [--repeats N] [--output report.json]\n  dotnet run --project src/InterviewForge.EvalHarness -- simulate-readiness [--output report.json]\n\nProvider config: InterviewForge__Llm__Provider=gemini|groq; key via Gemini__ApiKey/GEMINI_API_KEY or Groq__ApiKey/GROQ_API_KEY.");
    return 0;
}

if (parsed.Command == "simulate-readiness")
{
    var simulation = ReadinessSimulation.Run();
    var simulationJson = JsonSerializer.Serialize(simulation, new JsonSerializerOptions { WriteIndented = true });
    if (parsed.OutputPath is not null)
    {
        var simulationPath = Path.GetFullPath(parsed.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(simulationPath)!);
        await File.WriteAllTextAsync(simulationPath, simulationJson);
    }
    Console.WriteLine(simulationJson);
    return 0;
}

if (parsed.Command is not ("evaluate" or "validate") || string.IsNullOrWhiteSpace(parsed.DatasetPath))
{
    Console.Error.WriteLine("Expected 'validate <golden-set.jsonl>', 'evaluate <golden-set.jsonl>', or 'simulate-readiness'. Use --help for usage.");
    return 2;
}

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var examples = new List<GoldenExample>();
var lineNumber = 0;
foreach (var line in File.ReadLines(parsed.DatasetPath))
{
    lineNumber++;
    if (string.IsNullOrWhiteSpace(line)) continue;
    try
    {
        var example = JsonSerializer.Deserialize<GoldenExample>(line, json)
            ?? throw new InvalidDataException("JSON line decoded to null");
        example.Validate(lineNumber);
        examples.Add(example);
    }
    catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
    {
        Console.Error.WriteLine($"Invalid dataset line {lineNumber}: {ex.Message}");
        return 2;
    }
}

if (examples.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != examples.Count)
{
    Console.Error.WriteLine("Golden Set contains duplicate ids.");
    return 2;
}

var selected = examples.Where(x => x.Split == parsed.Split).ToList();
if (parsed.Command == "evaluate" && selected.Count == 0)
{
    Console.Error.WriteLine($"No examples found for split '{parsed.Split}'.");
    return 2;
}

var splitCounts = examples.GroupBy(x => x.Split).ToDictionary(g => g.Key, g => g.Count());
if (parsed.Command == "validate")
{
    var validationReport = new
    {
        valid = true,
        examples = examples.Count,
        dev = splitCounts.GetValueOrDefault("dev"),
        heldOut = splitCounts.GetValueOrDefault("held-out"),
        criteria = examples.Sum(x => x.Criteria.Count),
        humanLabeledAnswers = examples.Count(x => x.LabelSource == "human"),
        assistantCuratedAnswers = examples.Count(x => x.LabelSource == "assistant_curated"),
        routingExamples = examples.Count(x => x.RoutingCovered is not null),
        referenceSetReady = examples.Count is >= 30 and <= 50 && splitCounts.GetValueOrDefault("dev") > 0 && splitCounts.GetValueOrDefault("held-out") > 0
    };
    Console.WriteLine(JsonSerializer.Serialize(validationReport, new JsonSerializerOptions { WriteIndented = true }));
    return validationReport.referenceSetReady ? 0 : 1;
}

var provider = (Environment.GetEnvironmentVariable("InterviewForge__Llm__Provider") ?? "gemini").Trim().ToLowerInvariant();
if (provider is not ("gemini" or "groq"))
{
    Console.Error.WriteLine($"Unsupported provider '{provider}'. Use gemini or groq.");
    return 2;
}
var apiKey = provider == "groq"
    ? Environment.GetEnvironmentVariable("Groq__ApiKey") ?? Environment.GetEnvironmentVariable("GROQ_API_KEY") ?? Environment.GetEnvironmentVariable("InterviewForge__Llm__ApiKey")
    : Environment.GetEnvironmentVariable("Gemini__ApiKey") ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("InterviewForge__Llm__ApiKey");
if (string.IsNullOrWhiteSpace(apiKey))
{
    Console.Error.WriteLine(provider == "groq"
        ? "Set Groq__ApiKey (or GROQ_API_KEY) before running evaluate."
        : "Set Gemini__ApiKey (or GEMINI_API_KEY) before running evaluate.");
    return 2;
}

var defaultEndpoint = provider == "groq"
    ? "https://api.groq.com/openai/v1/chat/completions"
    : "https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
var endpoint = Environment.GetEnvironmentVariable("InterviewForge__Llm__Endpoint") ?? defaultEndpoint;
var defaultModel = provider == "groq" ? "openai/gpt-oss-20b" : "gemini-3.8-flash";
var model = Environment.GetEnvironmentVariable("InterviewForge__Llm__Model") ?? defaultModel;
var promptVersion = Environment.GetEnvironmentVariable("InterviewForge__Llm__PromptVersion") ?? "eval-v1";
var timeoutSeconds = int.TryParse(Environment.GetEnvironmentVariable("InterviewForge__Llm__TimeoutSeconds"), out var configuredTimeout)
    ? configuredTimeout : 120;
var maxOutputTokens = int.TryParse(Environment.GetEnvironmentVariable("InterviewForge__Llm__MaxOutputTokens"), out var configuredMaxTokens)
    ? configuredMaxTokens : 4096;
var options = new LlmOptions(endpoint, apiKey, model, provider, promptVersion, timeoutSeconds, 0.1, maxOutputTokens);
options.Validate();

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
ILlmClient llm = provider == "groq"
    ? new OpenAiCompatibleLlmClient(http, options)
    : new GeminiLlmClient(http, options);
var evaluator = new LlmEvaluationProvider(llm, promptVersion);
var interviewer = new LlmInterviewProvider(llm);
var counters = new MetricsAccumulator();

foreach (var example in selected)
{
    var expectedIds = example.Criteria.Select(x => x.CriterionId).ToHashSet();
    var criteria = example.Criteria.Select(c => new EvalCriterionView(c.CriterionId, c.VersionId, c.Statement, c.Dimension, c.Level)).ToList();
    var expected = example.Labels.ToDictionary(x => x.CriterionId);
    var repeatStatuses = new List<Dictionary<Guid, string>>();
    var repeatRouting = new List<bool>();

    for (var repeat = 0; repeat < parsed.Repeats; repeat++)
    {
        counters.EvaluationCalls++;
        try
        {
            var output = await evaluator.EvaluateAsync(
                new EvaluationRequest(Guid.NewGuid(), example.Question, example.Answer, criteria), CancellationToken.None);
            var validation = EvaluationValidator.Validate(expectedIds, output.Results, TextNormalizer.Normalize(example.Answer));
            counters.EvaluationResults++;
            counters.RawFragments += output.Results.Sum(x => x.Fragments.Count);
            counters.ValidFragments += validation.Results.Sum(x => x.Fragments.Count);

            var currentStatuses = new Dictionary<Guid, string>();
            foreach (var prediction in validation.Results)
            {
                currentStatuses[prediction.CriterionId] = prediction.CoverageStatus;
                var label = expected[prediction.CriterionId];
                counters.StatusComparisons++;
                counters.AddStatusComparison(label.CoverageStatus, prediction.CoverageStatus);
                counters.AddErrorComparison(label.ErrorTypes, prediction.FactualErrors.Select(x => x.Severity));
                if (label.S is not null && prediction.S is not null)
                {
                    counters.ScoreComparisons++;
                    if (label.S == prediction.S) counters.ScoreMatches++;
                    counters.ScoreAbsoluteError += Math.Abs((double)(label.S.Value - prediction.S.Value));
                }
            }
            repeatStatuses.Add(currentStatuses);
        }
        catch (InvalidAiResponseException)
        {
            counters.InvalidEvaluationResponses++;
            Console.Error.WriteLine($"Invalid evaluation response for {example.Id} repeat {repeat + 1}.");
        }
        catch (InvalidEvaluationException)
        {
            counters.InvalidEvaluationResponses++;
            Console.Error.WriteLine($"Evaluation validation failed for {example.Id} repeat {repeat + 1}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            counters.ProviderFailures++;
            Console.Error.WriteLine($"Provider failure for {example.Id} evaluation repeat {repeat + 1}: {ex.GetType().Name}");
        }

        if (example.RoutingCovered is not null)
        {
            var routeCriterion = example.Criteria.Single(x => x.CriterionId == example.RoutingCriterionId);
            counters.RoutingCalls++;
            try
            {
                var route = await interviewer.AssessRoutingAsync(
                    new RoutingRequest(Guid.NewGuid(), example.Question, example.Answer, routeCriterion.Statement), CancellationToken.None);
                counters.RoutingResults++;
                if (route.Covered == example.RoutingCovered.Value) counters.RoutingMatches++;
                if (example.FinalCovered is not null)
                {
                    counters.RoutingFinalComparisons++;
                    if (route.Covered != example.FinalCovered.Value) counters.RoutingFinalDisagreements++;
                }
                repeatRouting.Add(route.Covered);
            }
            catch (InvalidAiResponseException)
            {
                counters.InvalidRoutingResponses++;
                Console.Error.WriteLine($"Invalid routing response for {example.Id} repeat {repeat + 1}.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                counters.ProviderFailures++;
                Console.Error.WriteLine($"Provider failure for {example.Id} routing repeat {repeat + 1}: {ex.GetType().Name}");
            }
        }
    }

    for (var a = 0; a < repeatStatuses.Count; a++)
    for (var b = a + 1; b < repeatStatuses.Count; b++)
    foreach (var criterionId in expectedIds)
    {
        counters.StabilityComparisons++;
        if (repeatStatuses[a][criterionId] == repeatStatuses[b][criterionId]) counters.StabilityMatches++;
    }
    for (var a = 0; a < repeatRouting.Count; a++)
    for (var b = a + 1; b < repeatRouting.Count; b++)
    {
        counters.RoutingStabilityComparisons++;
        if (repeatRouting[a] == repeatRouting[b]) counters.RoutingStabilityMatches++;
    }
}

var report = counters.BuildReport(parsed.Split, selected.Count, parsed.Repeats, provider, model,
    $"{promptVersion}:{LlmEvaluationProvider.EvaluationPromptVersion}",
    selected.Count(x => x.LabelSource == "human"), selected.Count(x => x.LabelSource == "assistant_curated"),
    selected.Sum(x => x.Criteria.Count) * parsed.Repeats,
    selected.Sum(x => x.Labels.Count(label => label.S is not null)) * parsed.Repeats,
    selected.Count(x => x.RoutingCovered is not null) * parsed.Repeats);
var reportJson = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
if (parsed.OutputPath is not null)
{
    var fullOutputPath = Path.GetFullPath(parsed.OutputPath);
    Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
    await File.WriteAllTextAsync(fullOutputPath, reportJson);
}
Console.WriteLine(reportJson);
return counters.ProviderFailures == 0 ? 0 : 1;

sealed record HarnessOptions(string Command, string? DatasetPath, string Split, int Repeats, string? OutputPath, bool ShowHelp)
{
    public static HarnessOptions Parse(string[] args)
    {
        if (args.Length == 0 || args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h"))
            return new HarnessOptions("", null, "dev", 1, null, true);

        var command = args[0];
        var dataset = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) ? args[1] : null;
        var split = "dev";
        var repeats = 1;
        string? output = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] is "--split" && i + 1 < args.Length) split = args[++i];
            else if (args[i] is "--repeats" && i + 1 < args.Length && int.TryParse(args[++i], out var count)) repeats = count;
            else if (args[i] is "--output" && i + 1 < args.Length) output = args[++i];
            else if (args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unknown option: {args[i]}");
        }
        if (split is not ("dev" or "held-out")) throw new ArgumentException("--split must be dev or held-out");
        if (repeats is < 1 or > 20) throw new ArgumentOutOfRangeException(nameof(repeats), "--repeats must be from 1 to 20");
        return new HarnessOptions(command, dataset, split, repeats, output, false);
    }
}

sealed record GoldenExample(
    string Id,
    string Split,
    string LabelSource,
    string Question,
    string Answer,
    IReadOnlyList<GoldenCriterion> Criteria,
    IReadOnlyList<GoldenLabel> Labels,
    Guid? RoutingCriterionId = null,
    bool? RoutingCovered = null,
    bool? FinalCovered = null)
{
    public void Validate(int line)
    {
        if (string.IsNullOrWhiteSpace(Id) || Split is not ("dev" or "held-out") || LabelSource is not ("human" or "assistant_curated"))
            throw new InvalidDataException($"Line {line}: id, split, and labelSource ('human' or 'assistant_curated') are required");
        if (string.IsNullOrWhiteSpace(Question) || string.IsNullOrWhiteSpace(Answer) || Criteria.Count == 0)
            throw new InvalidDataException($"Line {line}: question, answer, and criteria are required");
        var ids = Criteria.Select(x => x.CriterionId).ToHashSet();
        if (ids.Count != Criteria.Count || Labels.Count != ids.Count || Labels.Any(x => !ids.Contains(x.CriterionId)) ||
            Labels.Select(x => x.CriterionId).Distinct().Count() != Labels.Count)
            throw new InvalidDataException($"Line {line}: labels must contain exactly one entry for each criterion");
        foreach (var c in Criteria)
            if (c.CriterionId == Guid.Empty || c.VersionId == Guid.Empty || string.IsNullOrWhiteSpace(c.Statement) ||
                c.Dimension is not ("K" or "P" or "E" or "A") || c.Level is not ("Junior" or "Middle" or "Senior"))
                throw new InvalidDataException($"Line {line}: invalid criterion {c.CriterionId}");
        foreach (var label in Labels)
            if (label.CoverageStatus is not ("revealed" or "partial" or "not_revealed" or "skipped") ||
                label.ErrorTypes.Any(t => t is not ("major" or "minor")))
                throw new InvalidDataException($"Line {line}: invalid label for {label.CriterionId}");
        foreach (var label in Labels)
            if (label.CoverageStatus == "skipped" ? label.S is not null : label.S is not (0m or 0.5m or 1m) ||
                (label.CoverageStatus == "not_revealed" && label.S != 0m))
                throw new InvalidDataException($"Line {line}: invalid score for {label.CriterionId}");
        foreach (var label in Labels)
            if (label.Fragments.Any(fragment => string.IsNullOrWhiteSpace(fragment) || !Answer.Contains(fragment, StringComparison.Ordinal)))
                throw new InvalidDataException($"Line {line}: every evidence fragment must be a literal substring of the answer");
        if (RoutingCovered is not null && (RoutingCriterionId is null || !ids.Contains(RoutingCriterionId.Value)))
            throw new InvalidDataException($"Line {line}: routing label requires a routingCriterionId in criteria");
        if (FinalCovered is not null && RoutingCovered is null)
            throw new InvalidDataException($"Line {line}: finalCovered requires routingCovered for discrepancy metrics");
    }
}

sealed record GoldenCriterion(Guid CriterionId, Guid VersionId, string Statement, string Dimension, string Level);
sealed record GoldenLabel(Guid CriterionId, string CoverageStatus, decimal? S, IReadOnlyList<string> ErrorTypes, IReadOnlyList<string> Fragments);

static class ReadinessSimulation
{
    public static object Run()
    {
        var now = DateTimeOffset.UtcNow;
        var scenarios = new[]
        {
            new Scenario("consistently_strong", [1d, 1d, 0.9d]),
            new Scenario("borderline", [0.7d, 0.65d, 0.6d]),
            new Scenario("mixed_evidence", [0.85d, 0.45d, 0.8d]),
            new Scenario("consistently_weak", [0.4d, 0.35d, 0.3d])
        };
        var cells = new List<object>();
        foreach (var scenario in scenarios)
        foreach (var interval in new[] { 70d, 80d, 90d })
        foreach (var threshold in new[] { 0.55d, 0.65d, 0.75d })
        foreach (var targetCriteria in new[] { 1, 2, 3, 5 })
        {
            var byLevel = new Dictionary<InterviewForge.Domain.Enums.Level, (double Alpha, double Beta)>();
            var levelParams = new ScoringParams(IntervalPercent: interval);
            var juniorEvidence = Enumerable.Range(0, 5).Select(_ => new EvidenceItem(scenario.Means[0], 1, now));
            var targetEvidence = Enumerable.Range(0, targetCriteria).Select(_ => new EvidenceItem(scenario.Means[1], 1, now));
            byLevel[InterviewForge.Domain.Enums.Level.Junior] = Scoring.Beta(juniorEvidence, now, levelParams);
            byLevel[InterviewForge.Domain.Enums.Level.Middle] = Scoring.Beta(targetEvidence, now, levelParams);
            var parameters = new ScoringParams(IntervalPercent: interval, LevelConfirmLowerBound: threshold);
            var input = new CriticalCompetencyInput(Guid.Empty, "simulation", InterviewForge.Domain.Enums.Level.Middle, targetCriteria, byLevel);
            var result = GradeReadiness.Decide(5, [input], parameters);
            var lowerBounds = byLevel.OrderBy(x => x.Key).ToDictionary(x => x.Key.ToString(), x => Scoring.LowerBound(x.Value.Alpha, x.Value.Beta, interval));
            cells.Add(new
            {
                scenario = scenario.Name,
                intervalPercent = interval,
                lowerBoundThreshold = threshold,
                minimumTargetCriteria = targetCriteria,
                lowerBounds,
                competencyStatus = result.Competencies[0].Status,
                verdict = result.VerdictCode
            });
        }
        return new
        {
            generatedAtUtc = now,
            note = "Synthetic deterministic sensitivity analysis; not a substitute for human-labeled Golden Set calibration.",
            scenarios,
            intervals = new[] { 70, 80, 90 },
            thresholds = new[] { 0.55, 0.65, 0.75 },
            targetCriterionCounts = new[] { 1, 2, 3, 5 },
            cells
        };
    }

    private sealed record Scenario(string Name, double[] Means);
}

sealed class MetricsAccumulator
{
    private static readonly string[] Statuses = ["revealed", "partial", "not_revealed", "skipped"];
    private readonly Dictionary<string, (long Tp, long Fp, long Fn)> _statuses = Statuses
        .ToDictionary(status => status, _ => default((long Tp, long Fp, long Fn)), StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, long>> _statusConfusion = Statuses
        .ToDictionary(actual => actual, _ => Statuses.ToDictionary(predicted => predicted, _ => 0L, StringComparer.Ordinal), StringComparer.Ordinal);
    private readonly Dictionary<string, (long Tp, long Fp, long Fn)> _errorTypes = new(StringComparer.Ordinal)
    {
        ["major"] = default,
        ["minor"] = default
    };

    public long EvaluationCalls, EvaluationResults, InvalidEvaluationResponses, InvalidRoutingResponses, ProviderFailures;
    public long StatusComparisons, StatusMatches, ScoreComparisons, ScoreMatches, RawFragments, ValidFragments;
    public double ScoreAbsoluteError;
    public long ErrorTypeComparisons, ErrorTypeExactMatches;
    public long StabilityComparisons, StabilityMatches, RoutingCalls, RoutingResults, RoutingMatches;
    public long RoutingStabilityComparisons, RoutingStabilityMatches, RoutingFinalComparisons, RoutingFinalDisagreements;
    public void AddStatusComparison(string expected, string predicted)
    {
        if (!_statuses.ContainsKey(expected) || !_statuses.ContainsKey(predicted)) return;
        _statusConfusion[expected][predicted]++;
        if (expected == predicted) StatusMatches++;
        foreach (var status in Statuses)
        {
            var counts = _statuses[status];
            if (expected == status && predicted == status) counts.Tp++;
            else if (expected != status && predicted == status) counts.Fp++;
            else if (expected == status && predicted != status) counts.Fn++;
            _statuses[status] = counts;
        }
    }
    public void AddErrorComparison(IEnumerable<string> expected, IEnumerable<string> predicted)
    {
        var gold = expected.ToHashSet(StringComparer.Ordinal);
        var actual = predicted.ToHashSet(StringComparer.Ordinal);
        ErrorTypeComparisons++;
        if (gold.SetEquals(actual)) ErrorTypeExactMatches++;
        foreach (var type in _errorTypes.Keys)
        {
            var counts = _errorTypes[type];
            if (gold.Contains(type) && actual.Contains(type)) counts.Tp++;
            else if (!gold.Contains(type) && actual.Contains(type)) counts.Fp++;
            else if (gold.Contains(type) && !actual.Contains(type)) counts.Fn++;
            _errorTypes[type] = counts;
        }
    }

    public object BuildReport(string split, int examples, int repeats, string provider, string model, string promptVersion,
        int humanLabeledExamples, int assistantCuratedExamples, int expectedCriterionComparisons,
        int expectedScoreComparisons, int expectedRoutingComparisons)
    {
        object Prf((long Tp, long Fp, long Fn) c) => new
        {
            precision = Ratio(c.Tp, c.Tp + c.Fp),
            recall = Ratio(c.Tp, c.Tp + c.Fn),
            f1 = Ratio(2 * c.Tp, 2 * c.Tp + c.Fp + c.Fn),
            truePositive = c.Tp,
            falsePositive = c.Fp,
            falseNegative = c.Fn
        };
        var totalCalls = EvaluationCalls + RoutingCalls;
        var invalid = InvalidEvaluationResponses + InvalidRoutingResponses;
        var perStatus = _statuses.ToDictionary(x => x.Key, x => Prf(x.Value), StringComparer.Ordinal);
        var macroF1 = _statuses.Values.Select(c => Ratio(2 * c.Tp, 2 * c.Tp + c.Fp + c.Fn))
            .Where(value => value is not null).Select(value => value!.Value).ToArray();
        return new
        {
            generatedAtUtc = DateTimeOffset.UtcNow,
            split,
            examples,
            repeats,
            labelProvenance = new
            {
                humanLabeledExamples,
                assistantCuratedExamples,
                independentHumanGroundTruth = humanLabeledExamples == examples && examples > 0
            },
            provider,
            model,
            promptVersion,
            calls = new { evaluation = EvaluationCalls, routing = RoutingCalls, invalidResponses = invalid, providerFailures = ProviderFailures,
                invalidResponseRate = Ratio(invalid, totalCalls) },
            evaluation = new { completed = EvaluationResults, responseCompletionRate = Ratio(EvaluationResults, EvaluationCalls),
                statusAgreement = Ratio(StatusMatches, StatusComparisons), statusComparisons = StatusComparisons,
                statusComparisonCoverage = Ratio(StatusComparisons, expectedCriterionComparisons),
                statusMacroF1 = macroF1.Length == 0 ? (double?)null : macroF1.Average(),
                statusByClass = perStatus, statusConfusion = _statusConfusion,
                scoreExactAgreement = Ratio(ScoreMatches, ScoreComparisons),
                scoreComparisonCoverage = Ratio(ScoreComparisons, expectedScoreComparisons),
                scoreMeanAbsoluteError = ScoreComparisons == 0 ? (double?)null : ScoreAbsoluteError / ScoreComparisons,
                scoreComparisons = ScoreComparisons, errorTypeExactAgreement = Ratio(ErrorTypeExactMatches, ErrorTypeComparisons),
                errors = new { major = Prf(_errorTypes["major"]), minor = Prf(_errorTypes["minor"]) },
                evidenceFragments = new { valid = ValidFragments, total = RawFragments, validity = Ratio(ValidFragments, RawFragments) } },
            stability = new { statusAgreement = Ratio(StabilityMatches, StabilityComparisons), pairs = StabilityComparisons,
                routingAgreement = Ratio(RoutingStabilityMatches, RoutingStabilityComparisons), routingPairs = RoutingStabilityComparisons },
            routing = new { accuracy = Ratio(RoutingMatches, RoutingResults), comparisons = RoutingResults,
                responseCompletionRate = Ratio(RoutingResults, RoutingCalls), comparisonCoverage = Ratio(RoutingResults, expectedRoutingComparisons),
                finalCoverageDisagreementRate = Ratio(RoutingFinalDisagreements, RoutingFinalComparisons), finalCoverageComparisons = RoutingFinalComparisons }
        };
    }

    private static double? Ratio(long numerator, long denominator) => denominator == 0 ? null : (double)numerator / denominator;
}
