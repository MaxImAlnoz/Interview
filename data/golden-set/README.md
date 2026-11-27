# Coursework evaluation reference set for EvalHarness

`golden-set.jsonl` contains 30 assistant-curated coursework examples with explicit `labelSource: "assistant_curated"`. These are illustrative expected labels for exercising EvalHarness; they are not independent human ground truth and must not be described as calibrated quality measurements. A later reviewer can replace any label with a checked human label (`labelSource: "human"`). Use `golden-set.schema.json` for the record format.

The dataset keeps roughly two thirds in `dev` and one third in `held-out` so both harness paths can be demonstrated. Since these labels were authored for coursework, `held-out` is only a demonstration split and does not provide independent validation.

Each record includes the question, answer, every criterion shown to the evaluator, and one reference label per criterion. Evidence fragments are exact substrings of the answer. Optional routing labels name the criterion and record the expected route and final coverage for that same criterion.

## Run

Select the provider and set its key in the process environment, then run from the repository root. For Gemini:

```powershell
dotnet run --project src/InterviewForge.EvalHarness -- evaluate data/golden-set/golden-set.jsonl --split dev --repeats 3 --output artifacts/eval-dev.json
```

For the project's Groq provider (OpenAI-compatible API):

```powershell
$env:InterviewForge__Llm__Provider = 'groq'
$env:GROQ_API_KEY = '...'
dotnet run --project src/InterviewForge.EvalHarness -- evaluate data/golden-set/golden-set.jsonl --split dev --repeats 3 --output artifacts/eval-dev.json
```

Optional settings use `InterviewForge__Llm__Endpoint`, `InterviewForge__Llm__Model`, `InterviewForge__Llm__PromptVersion`, `InterviewForge__Llm__TimeoutSeconds`, and `InterviewForge__Llm__MaxOutputTokens`. The harness defaults to Gemini for backwards compatibility; Groq defaults to `openai/gpt-oss-20b`. It never prints the API key. Reports include label provenance, per-status precision/recall/F1 and a confusion matrix. `statusMacroF1` and accuracy are descriptive only when labels are `assistant_curated`; the report explicitly marks whether every selected example has independent human labels.

Run held-out separately after prompt or parameter choices are frozen:

```powershell
dotnet run --project src/InterviewForge.EvalHarness -- evaluate data/golden-set/golden-set.jsonl --split held-out --repeats 3 --output artifacts/eval-held-out.json
```

The harness reports status and score agreement, major/minor error precision and recall, evidence-fragment validity, invalid response rate, repeat stability, routing accuracy, and routing/final-coverage disagreement. The report contains aggregate metrics and example counts, not answer text. Repeated calls consume provider quota and may incur charges under the selected account's terms.

## Current coursework runs (2026-11-15)

- `../../artifacts/eval-groq-held-out.json` is a one-pass baseline using the original evaluation prompt. It has 10 examples, 0 human labels, and 5 invalid evaluation responses out of 18 total evaluation/routing calls. Its perfect agreement values are conditional on only 5 valid evaluations and must not be presented as model accuracy.
- `../../artifacts/eval-groq-dev-evaluation-v2.json` checks the revised evaluation prompt on dev: 20 examples, 0 human labels, 19/20 evaluation responses completed, status agreement 73.7%, status macro-F1 68.5%, score MAE 0.184, routing accuracy 93.8%. Major/minor factual-error recall is 0% against the current assistant-curated labels. Evidence fragment validity is 100% among returned fragments.

The error labels in coursework examples `007`, `008`, `009`, `015`, `016`, `021`, `022`, `028`, and `029` deserve expert review. Several describe omissions, preferences, or risky engineering choices rather than clearly false factual claims; `022` is context-dependent. Keep these metrics descriptive until a reviewer confirms the labels and the set has enough independent human-labeled examples. Do not use either report to claim calibration.

## Readiness sensitivity simulation

Before human labels are available, run the deterministic sensitivity grid to inspect the effect of the configured Beta interval, lower-bound threshold, and number of target-level criteria:

```powershell
dotnet run --project src/InterviewForge.EvalHarness -- simulate-readiness --output artifacts/readiness-simulation.json
```

This is a synthetic parameter sensitivity analysis only. It must not be treated as a quality result or used to claim calibrated thresholds.
