using System.Text.Json;
using InterviewForge.Domain.Enums;
using InterviewForge.Domain.Rules;
using InterviewForge.Infrastructure.Interviews;
using InterviewForge.Infrastructure.Queue;
using Npgsql;

namespace InterviewForge.Infrastructure.Worker;

/// <summary>
/// finalize_interview (§10.3, §15.4; патч P4, P5, P6, P11, P12): одна транзакция —
/// lock interview → lease (с блокировкой своей строки job) → готовность оценок → (defer | применение Evidence, кэш, final_covered, snapshot, completed, build_report).
/// НЕ компилировалось с реальным Npgsql — SQL и сценарии проверены tools/finalize_verify.py.
/// </summary>
public class FinalizeInterviewHandler(NpgsqlDataSource db, ScoringParams scoring, WorkerOptions options, string workerId) : IJobHandler
{
    public string JobType => "finalize_interview";

    private sealed record ResultMeta(Guid VersionId);

    public async Task HandleAsync(ClaimedJob job, CancellationToken ct)
    {
        var interviewId = job.InterviewId ?? throw new InvalidOperationException("finalize_interview без interview_id");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // 1. interview (§10.3 п.3–4)
        string status, finishReason, targetLevel, configSnapshot; Guid profileId; bool deadlinePassed, coveragePartial; double secsToDeadline;
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.LockForFinalize, ("id", interviewId)))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new KeyNotFoundException($"Интервью {interviewId} не найдено");
            status = r.GetString(0); profileId = r.GetGuid(1); finishReason = r.GetString(2); deadlinePassed = r.GetBoolean(3);
            secsToDeadline = r.GetDouble(4); targetLevel = r.GetString(5); coveragePartial = r.GetBoolean(6);
            configSnapshot = r.GetString(7);
        }
        var scoringForInterview = ReadScoringSnapshot(configSnapshot, scoring);
        var calculationVersion = ReadString(configSnapshot, "calculation_version") ?? options.CalculationVersion;
        var minMeaningfulAnswers = ReadInt(configSnapshot, "min_meaningful_answers") ?? options.MinMeaningfulAnswers;
        var minCriteriaForCritical = ReadInt(configSnapshot, "min_criteria_for_critical_competency") ?? options.MinCriteriaForCriticalCompetency;
        if (status != "finishing") { await SucceedOrRollbackAsync(conn, tx, job, ct); return; }      // уже completed/failed: no-op

        // 2. свой job (P11) + проверка аренды (§10.3 п.5)
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.LeaseLock, ("id", job.Id), ("worker", workerId), ("leaseToken", job.LeaseToken)))
            if (await cmd.ExecuteScalarAsync(ct) is null) { await tx.RollbackAsync(ct); return; }

        // 3. готовность оценок (§10.2); ожидание не должно зависеть только от дедлайна — будит evaluate_answer (§10.4)
        long notReady;
        await using (var cmd = Tx.Cmd(conn, tx, EvaluationJobsSql.CountNotReady, ("interviewId", interviewId)))
            notReady = (long)(await cmd.ExecuteScalarAsync(ct))!;
        if (notReady > 0 && !deadlinePassed)
        {
            // defer: attempts не растёт, defer_count растёт; проснёмся раньше, если оценки закончатся (WakeFinalize)
            if (await Tx.FencedAsync(conn, tx, JobQueueSql.Defer, job, workerId, ct, ("delaySeconds", Math.Max(1.0, secsToDeadline)))) await tx.CommitAsync(ct);
            else await tx.RollbackAsync(ct);
            return;
        }

        // 4. применение (§10.3 п.8)
        var rows = new List<FinalizeResultRow>(); var versions = new Dictionary<Guid, Guid>();
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.ResultsToApply, ("interviewId", interviewId)))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var id = r.GetGuid(0); versions[id] = r.GetGuid(2);
                rows.Add(new FinalizeResultRow(id, r.GetGuid(1), new GroupKey(r.GetGuid(3), r.GetString(4), Enum.Parse<Level>(r.GetString(5))),
                    r.GetString(6), r.IsDBNull(7) ? null : r.GetDouble(7), r.GetInt32(8), r.GetInt32(9), r.GetDouble(10)));
            }
        }
        var answeredCriteria = new List<(GroupKey, Guid)>();
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.AnsweredTurnCriteria, ("interviewId", interviewId)))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                answeredCriteria.Add((new GroupKey(r.GetGuid(0), r.GetString(1), Enum.Parse<Level>(r.GetString(2))), r.GetGuid(3)));
        }
        var evidence = Finalization.BuildEvidence(rows, Finalization.NGroups(answeredCriteria), scoringForInterview);

        // кэш (§9.6): создать строки → заблокировать в детерминированном порядке → вставить Evidence → пересчитать из журнала
        var keys = evidence.Select(e => e.Group).Distinct().OrderBy(KeyOrder, StringComparer.Ordinal).ToList();
        foreach (var k in keys)
            await Tx.ExecAsync(conn, tx, FinalizeJobsSql.EnsureCacheRow, ct, ("profileId", profileId), ("competencyId", k.CompetencyId), ("dimension", k.Dimension),
                ("level", k.Level.ToString()), ("alpha0", scoringForInterview.PriorAlpha), ("beta0", scoringForInterview.PriorBeta), ("calcVersion", calculationVersion));
        foreach (var k in keys)
            await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.LockCacheRow, ("profileId", profileId), ("competencyId", k.CompetencyId), ("dimension", k.Dimension), ("level", k.Level.ToString())))
                await cmd.ExecuteScalarAsync(ct);

        foreach (var e in evidence)
            await Tx.ExecAsync(conn, tx, FinalizeJobsSql.InsertEvidence, ct, ("resultId", e.ResultId), ("profileId", profileId), ("interviewId", interviewId),
                ("criterionId", e.CriterionId), ("versionId", versions[e.ResultId]), ("competencyId", e.Group.CompetencyId), ("dimension", e.Group.Dimension),
                ("level", e.Group.Level.ToString()), ("sRaw", e.SRaw), ("sEff", e.SEff), ("k", e.K), ("calcVersion", calculationVersion));
        await Tx.ExecAsync(conn, tx, FinalizeJobsSql.MarkApplied, ct, ("ids", rows.Select(r => r.ResultId).ToArray()));

        var now = DateTimeOffset.UtcNow;
        foreach (var k in keys)
        {
            var (alpha, beta) = Scoring.Beta(await JournalAsync(conn, tx, FinalizeJobsSql.GroupJournal, profileId, k.CompetencyId, k.Dimension, k.Level, ct), now, scoringForInterview);
            long? lastId; int sessions;
            await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.GroupStats, ("profileId", profileId), ("competencyId", k.CompetencyId), ("dimension", k.Dimension), ("level", k.Level.ToString())))
            {
                await using var r = await cmd.ExecuteReaderAsync(ct); await r.ReadAsync(ct);
                lastId = r.IsDBNull(0) ? null : r.GetInt64(0); sessions = r.GetInt32(1);
            }
            await Tx.ExecAsync(conn, tx, FinalizeJobsSql.UpdateCache, ct, ("alpha", alpha), ("beta", beta), ("lastEventId", lastId), ("calcVersion", calculationVersion),
                ("sessions", sessions), ("profileId", profileId), ("competencyId", k.CompetencyId), ("dimension", k.Dimension), ("level", k.Level.ToString()));
        }

        // счётчики компетенций (пересчёт из журнала, §9.7) и user_competency
        var target = Enum.Parse<Level>(targetLevel);
        var critical = new List<(Guid Id, string Name)>();
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.CriticalCompetencies, ("interviewId", interviewId)))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) critical.Add((r.GetGuid(0), r.GetString(1)));
        }
        var stats = new Dictionary<Guid, (int Events, double NEff, int Tasks, int Sessions, int TargetCriteria, int Modes)>();
        var competencyIds = evidence.Select(e => e.Group.CompetencyId).Concat(critical.Select(c => c.Id)).Distinct().OrderBy(g => g.ToString("D"), StringComparer.Ordinal).ToList();
        foreach (var cid in competencyIds)
            await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.CompetencyStats, ("profileId", profileId), ("competencyId", cid), ("targetLevel", targetLevel)))
            {
                await using var r = await cmd.ExecuteReaderAsync(ct); await r.ReadAsync(ct);
                stats[cid] = (r.GetInt32(0), r.GetDouble(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5));
            }
        foreach (var cid in evidence.Select(e => e.Group.CompetencyId).Distinct().OrderBy(g => g.ToString("D"), StringComparer.Ordinal))
        {
            var st = stats[cid];
            var summary = JsonSerializer.Serialize(new { evidence_count = st.Events, tasks = st.Tasks, sessions = st.Sessions, modes = st.Modes, confidence = Finalization.Confidence(st.NEff, st.Tasks, st.Sessions, st.Modes) });
            await Tx.ExecAsync(conn, tx, FinalizeJobsSql.UpsertUserCompetency, ct, ("profileId", profileId), ("competencyId", cid), ("summary", summary));
        }

        // final_covered (§7.7) и snapshot отчёта (§15.4)
        await Tx.ExecAsync(conn, tx, FinalizeJobsSql.SetFinalCovered, ct, ("interviewId", interviewId));
        var coverage = new List<SnapshotCoverage>();
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.CoverageRows, ("interviewId", interviewId)))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) coverage.Add(new SnapshotCoverage(
                r.GetGuid(0), r.GetBoolean(1), r.GetBoolean(2), r.GetBoolean(3), r.GetString(4)));
        }
        var byResult = evidence.ToDictionary(e => e.ResultId);
        var snapEvidence = new List<SnapshotEvidence>();
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.SnapshotEvidenceRows, ("interviewId", interviewId)))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var rid = r.GetGuid(0); byResult.TryGetValue(rid, out var applied);
                var frags = JsonSerializer.Deserialize<List<string>>(r.GetString(8)) ?? [];
                var errs = (JsonSerializer.Deserialize<List<JsonElement>>(r.GetString(9)) ?? [])
                    .Select(x => new FactualError(x.GetProperty("severity").GetString()!, x.GetProperty("description").GetString()!)).ToList();
                snapEvidence.Add(new SnapshotEvidence(rid, r.GetInt32(1), r.GetString(2), r.GetGuid(3), r.GetInt32(4), r.GetString(5), r.GetString(6),
                    r.IsDBNull(7) ? null : r.GetDouble(7), applied?.SEff, frags, errs, r.IsDBNull(10) ? null : r.GetString(10)));
            }
        }
        var unavailable = new List<SnapshotUnavailable>();
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.UnavailableAnswers, ("interviewId", interviewId)))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) unavailable.Add(new SnapshotUnavailable(r.GetGuid(0), r.GetInt32(1)));
        }
        int accepted, meaningful;
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.AnswerCount, ("interviewId", interviewId))) accepted = (int)(await cmd.ExecuteScalarAsync(ct))!;
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.MeaningfulAnswers, ("interviewId", interviewId))) meaningful = (int)(await cmd.ExecuteScalarAsync(ct))!;

        var criticalInputs = new List<CriticalCompetencyInput>();
        foreach (var (cid, name) in critical)
        {
            var byLevel = new Dictionary<Level, (double, double)>();
            for (var l = Level.Junior; l <= target; l++)
            {
                var items = await JournalAsync(conn, tx, FinalizeJobsSql.LevelJournal, profileId, cid, null, l, ct);
                if (items.Count > 0) byLevel[l] = Scoring.Beta(items, now, scoringForInterview);
            }
            criticalInputs.Add(new CriticalCompetencyInput(cid, name, target, stats[cid].TargetCriteria, byLevel));
        }
        var readiness = GradeReadiness.Decide(meaningful, criticalInputs, scoringForInterview, minMeaningfulAnswers, minCriteriaForCritical);
        var confidence = stats.Where(s => evidence.Any(e => e.Group.CompetencyId == s.Key)).OrderBy(s => s.Key.ToString("D"), StringComparer.Ordinal)
            .Select(s => new SnapshotConfidence(s.Key, Finalization.Confidence(s.Value.NEff, s.Value.Tasks, s.Value.Sessions, s.Value.Modes), s.Value.Tasks, s.Value.Sessions, s.Value.Modes)).ToList();
        var interviewLanguage = ReadString(configSnapshot, "interview_language") ?? "ru";
        var interviewMode = ReadString(configSnapshot, "mode") ?? "practice";
        var questionType = ReadString(configSnapshot, "question_type") ?? "practice";
        var selectedTechnologies = ReadStringArray(configSnapshot, "technologies");
        var snapshot = ReportSnapshotBuilder.Build(new ReportInputs(interviewId, profileId, targetLevel, finishReason, now, accepted, meaningful, coveragePartial,
            calculationVersion, snapEvidence, Finalization.Summaries(evidence), confidence, coverage, unavailable, readiness,
            selectedTechnologies, interviewLanguage, interviewMode, questionType));

        // завершение (§10.3 п.8): completed + snapshot + build_report + событие — в той же транзакции
        if (await Tx.ExecAsync(conn, tx, FinalizeJobsSql.CompleteInterview, ct, ("id", interviewId)) != 1) throw new InvalidOperationException("Интервью уже не finishing");
        await Tx.ExecAsync(conn, tx, FinalizeJobsSql.InsertReport, ct, ("interviewId", interviewId), ("snapshot", snapshot));
        await using (var e = new NpgsqlCommand(JobQueueSql.Enqueue, conn, tx))
        {
            e.Parameters.AddWithValue("jobType", "build_report");
            e.Parameters.AddWithValue("interviewId", interviewId);
            e.Parameters.AddWithValue("payload", """{"reportVersion":1}""");
            e.Parameters.AddWithValue("dedupeKey", $"build_report:{interviewId}:1");
            e.Parameters.AddWithValue("maxAttempts", options.BuildReportMaxAttempts);
            e.Parameters.Add(new NpgsqlParameter("runAfter", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = DBNull.Value });
            await e.ExecuteScalarAsync(ct);
        }
        await Tx.EventAsync(conn, tx, interviewId, "interview.completed", $$"""{"reportVersion":1}""", ct);
        await SucceedOrRollbackAsync(conn, tx, job, ct);
    }

    /// <summary>
    /// Dead-letter finalize (§12.4, P5): recovery ограничен. Пока recovery_count &lt; FinalizeMaxRecoveryCycles — задание НЕ помечается handled:
    /// его восстанавливает Reconciler (этап 7, увеличивая recovery_count). Лимит исчерпан → failed(finalize_exhausted) + alert-событие, handled_at.
    /// </summary>
    public async Task HandleDeadAsync(ClaimedJob job, CancellationToken ct)
    {
        var interviewId = job.InterviewId ?? throw new InvalidOperationException("finalize_interview без interview_id");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        string status;
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.LockForFinalize, ("id", interviewId)))
        {
            await using var r = await cmd.ExecuteReaderAsync(ct); await r.ReadAsync(ct); status = r.GetString(0);
        }
        int recovery;
        await using (var cmd = Tx.Cmd(conn, tx, FinalizeJobsSql.JobRecoveryCount, ("id", job.Id))) recovery = (int)(await cmd.ExecuteScalarAsync(ct))!;

        if (status != "finishing") await Tx.ExecAsync(conn, tx, JobQueueSql.MarkHandled, ct, ("id", job.Id));      // восстанавливать нечего
        else if (recovery >= options.FinalizeMaxRecoveryCycles)
        {
            await Tx.ExecAsync(conn, tx, FinalizeJobsSql.FailFinalizeExhausted, ct, ("id", interviewId));
            await Tx.EventAsync(conn, tx, interviewId, "interview.failed", """{"reason":"finalize_exhausted"}""", ct);
            await Tx.EventAsync(conn, tx, interviewId, "alert.finalize_exhausted", $$"""{"jobId":"{{job.Id}}","recoveryCount":{{recovery}}}""", ct);
            await Tx.ExecAsync(conn, tx, JobQueueSql.MarkHandled, ct, ("id", job.Id));
        }
        await tx.CommitAsync(ct);
    }

    private static string KeyOrder(GroupKey k) => $"{k.CompetencyId:D}|{k.Dimension}|{(int)k.Level}";

    public static ScoringParams ReadScoringSnapshot(string json, ScoringParams fallback)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("scoring", out var s) || s.ValueKind != JsonValueKind.Object) return fallback;
        double Read(string name, double value) => s.TryGetProperty(name, out var p) && p.TryGetDouble(out var parsed) ? parsed : value;
        return new ScoringParams(
            Read("penalty_major", fallback.PenaltyMajor), Read("penalty_minor", fallback.PenaltyMinor), Read("penalty_cap", fallback.PenaltyCap),
            Read("k_base", fallback.KBase), Read("n_cap", fallback.NCap), Read("half_life_days", fallback.HalfLifeDays),
            Read("prior_alpha", fallback.PriorAlpha), Read("prior_beta", fallback.PriorBeta),
            Read("level_confirm_lower_bound", fallback.LevelConfirmLowerBound), Read("interval_percent", fallback.IntervalPercent));
    }

    private static string? ReadString(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    }

    private static IReadOnlyList<string> ReadStringArray(string json, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray()
                : Array.Empty<string>();
        }
        catch (JsonException) { return Array.Empty<string>(); }
    }

    private static int? ReadInt(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty(name, out var p) && p.TryGetInt32(out var value) ? value : null;
    }

    private static async Task<List<EvidenceItem>> JournalAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, Guid profileId, Guid competencyId,
        string? dimension, Level level, CancellationToken ct)
    {
        var ps = new List<(string, object?)> { ("profileId", profileId), ("competencyId", competencyId), ("level", level.ToString()) };
        if (dimension is not null) ps.Add(("dimension", dimension));
        var list = new List<EvidenceItem>();
        await using var cmd = Tx.Cmd(conn, tx, sql, ps.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(new EvidenceItem(r.GetDouble(0), r.GetDouble(1), r.GetFieldValue<DateTimeOffset>(2)));
        return list;
    }

    private async Task SucceedOrRollbackAsync(NpgsqlConnection conn, NpgsqlTransaction tx, ClaimedJob job, CancellationToken ct)
    {
        if (await Tx.FencedAsync(conn, tx, JobQueueSql.Succeed, job, workerId, ct)) await tx.CommitAsync(ct);
        else await tx.RollbackAsync(ct);       // аренда потеряна: результат откатывается (§11.5)
    }
}
