using InterviewForge.Infrastructure.Queue;
using InterviewForge.Infrastructure.Worker;

namespace InterviewForge.Infrastructure.Tests;

/// <summary>
/// Тесты цикла Worker на фейковой очереди и фейковых обработчиках (без БД).
/// ВНИМАНИЕ: автором кода не запускались (в среде разработки не было .NET SDK) — прогнать `dotnet test` у себя.
/// </summary>
public class WorkerLoopTests
{
    private static readonly WorkerLoopOptions Fast = new(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(10));

    private static ClaimedJob Job(string type = "t", string status = "running")
        => new(Guid.NewGuid(), type, "{}", status, 0, 3, 1, Guid.NewGuid());

    private sealed class FakeQueue : IJobQueue
    {
        private readonly object _gate = new();
        public Queue<ClaimedJob> ToClaim { get; } = new();
        public Func<ClaimedJob, bool> HeartbeatResult { get; set; } = _ => true;
        public string? FailResult { get; set; } = "pending";
        public List<(ClaimedJob Job, string Error)> Fails { get; } = new();
        public int Heartbeats;

        public Task<ClaimedJob?> ClaimAsync(TimeSpan lease, CancellationToken ct = default)
        {
            lock (_gate) return Task.FromResult(ToClaim.TryDequeue(out var j) ? j : null);
        }
        public Task<bool> HeartbeatAsync(ClaimedJob j, TimeSpan lease, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Heartbeats);
            return Task.FromResult(HeartbeatResult(j));
        }
        public Task<string?> FailAsync(ClaimedJob j, string error, CancellationToken ct = default)
        {
            lock (_gate) Fails.Add((j, error));
            return Task.FromResult(FailResult);
        }
    }

    private sealed class FakeHandler(string type) : IJobHandler
    {
        public string JobType => type;
        public Func<ClaimedJob, CancellationToken, Task> OnHandle { get; set; } = (_, _) => Task.CompletedTask;
        public Func<ClaimedJob, Task> OnDead { get; set; } = _ => Task.CompletedTask;
        public List<ClaimedJob> Handled { get; } = new();
        public List<ClaimedJob> Dead { get; } = new();
        public async Task HandleAsync(ClaimedJob job, CancellationToken ct) { lock (Handled) Handled.Add(job); await OnHandle(job, ct); }
        public async Task HandleDeadAsync(ClaimedJob job, CancellationToken ct) { lock (Dead) Dead.Add(job); await OnDead(job); }
    }

    private static WorkerLoop Loop(FakeQueue q, params IJobHandler[] hs) => new(q, hs, Fast);

    [Fact]
    public async Task Success_NoFail_NoDeadLetter()
    {
        var q = new FakeQueue(); var h = new FakeHandler("t");
        await Loop(q, h).ProcessAsync(Job(), CancellationToken.None);
        Assert.Single(h.Handled); Assert.Empty(q.Fails); Assert.Empty(h.Dead);
    }

    [Fact]
    public async Task Exception_CallsFail_WithTypeAndMessage_NoDeadLetterWhenPending()
    {
        var q = new FakeQueue { FailResult = "pending" };
        var h = new FakeHandler("t") { OnHandle = (_, _) => throw new InvalidOperationException("boom") };
        await Loop(q, h).ProcessAsync(Job(), CancellationToken.None);
        var f = Assert.Single(q.Fails);
        Assert.Contains("InvalidOperationException", f.Error); Assert.Contains("boom", f.Error);
        Assert.Empty(h.Dead);
    }

    [Fact]
    public async Task LongErrorMessage_IsTruncated()
    {
        var q = new FakeQueue();
        var h = new FakeHandler("t") { OnHandle = (_, _) => throw new Exception(new string('x', 10_000)) };
        await Loop(q, h).ProcessAsync(Job(), CancellationToken.None);
        Assert.True(q.Fails.Single().Error.Length <= 2000);
    }

    [Fact]
    public async Task Exception_WhenFailReturnsDead_RunsDeadLetterWithDeadStatus()
    {
        var q = new FakeQueue { FailResult = "dead" };
        var h = new FakeHandler("t") { OnHandle = (_, _) => throw new Exception("x") };
        var job = Job();
        await Loop(q, h).ProcessAsync(job, CancellationToken.None);
        var d = Assert.Single(h.Dead);
        Assert.Equal(job.Id, d.Id); Assert.Equal("dead", d.Status);
    }

    [Fact]
    public async Task Exception_WhenLeaseLostOnFail_NoDeadLetter()
    {
        var q = new FakeQueue { FailResult = null };
        var h = new FakeHandler("t") { OnHandle = (_, _) => throw new Exception("x") };
        await Loop(q, h).ProcessAsync(Job(), CancellationToken.None);
        Assert.Empty(h.Dead);
    }

    [Fact]
    public async Task ClaimedDeadJob_OnlyDeadLetter_NeverExecuted_NeverFailed()
    {
        var q = new FakeQueue(); var h = new FakeHandler("t");
        await Loop(q, h).ProcessAsync(Job(status: "dead"), CancellationToken.None);
        Assert.Empty(h.Handled); Assert.Empty(q.Fails); Assert.Single(h.Dead);
    }

    [Fact]
    public async Task DeadLetterHandlerThrows_ProcessAsyncDoesNotThrow()
    {
        var q = new FakeQueue { FailResult = "dead" };
        var h = new FakeHandler("t") { OnHandle = (_, _) => throw new Exception("x"), OnDead = _ => throw new Exception("dead handler failed") };
        await Loop(q, h).ProcessAsync(Job(), CancellationToken.None);      // handled_at останется NULL — подберёт Reconciler
        Assert.Single(h.Dead);
    }

    [Fact]
    public async Task UnknownJobType_Running_IsFailed()
    {
        var q = new FakeQueue();
        await Loop(q, new FakeHandler("known")).ProcessAsync(Job("unknown"), CancellationToken.None);
        Assert.Contains("unknown", Assert.Single(q.Fails).Error);
    }

    [Fact]
    public async Task UnknownJobType_Dead_IsNotFailed()
    {
        var q = new FakeQueue();
        await Loop(q, new FakeHandler("known")).ProcessAsync(Job("unknown", "dead"), CancellationToken.None);
        Assert.Empty(q.Fails);
    }

    [Fact]
    public async Task Heartbeat_RunsWhileHandlerWorks_AndStopsAfter()
    {
        var q = new FakeQueue();
        var h = new FakeHandler("t") { OnHandle = async (_, ct) => await Task.Delay(200, ct) };
        await Loop(q, h).ProcessAsync(Job(), CancellationToken.None);
        var during = Volatile.Read(ref q.Heartbeats);
        Assert.True(during >= 2, $"ожидалось ≥ 2 heartbeat за 200 мс при периоде 30 мс, было {during}");
        await Task.Delay(120);
        Assert.Equal(during, Volatile.Read(ref q.Heartbeats));      // после завершения handler heartbeat остановлен
    }

    [Fact]
    public async Task HeartbeatReportsLeaseLost_CancelsHandler_NoFail()
    {
        var q = new FakeQueue { HeartbeatResult = _ => false };
        CancellationToken seen = default;
        var h = new FakeHandler("t") { OnHandle = async (_, ct) => { seen = ct; await Task.Delay(Timeout.Infinite, ct); } };
        await Loop(q, h).ProcessAsync(Job(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(seen.IsCancellationRequested); Assert.Empty(q.Fails); Assert.Empty(h.Dead);
    }

    [Fact]
    public async Task Shutdown_CancelsHandler_NoFail()
    {
        var q = new FakeQueue(); using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var h = new FakeHandler("t") { OnHandle = async (_, ct) => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); } };
        var run = Loop(q, h).ProcessAsync(Job(), cts.Token);
        await started.Task; cts.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(q.Fails);       // аренда истечёт сама, задание подхватит другой Worker (P3)
    }

    [Fact]
    public async Task HandlerOwnTimeout_IsAnAttemptError_NotSilentlyIgnored()
    {
        var q = new FakeQueue();      // OperationCanceledException без отмены наших токенов (например, таймаут HttpClient) = ошибка попытки
        var h = new FakeHandler("t") { OnHandle = (_, _) => throw new TaskCanceledException("http timeout") };
        await Loop(q, h).ProcessAsync(Job(), CancellationToken.None);
        Assert.Single(q.Fails);
    }

    [Fact]
    public async Task RunAsync_ProcessesAllJobs_WithConcurrency_AndStopsOnCancel()
    {
        var q = new FakeQueue(); for (var i = 0; i < 5; i++) q.ToClaim.Enqueue(Job());
        using var cts = new CancellationTokenSource(); var done = 0;
        var h = new FakeHandler("t") { OnHandle = (_, _) => { if (Interlocked.Increment(ref done) == 5) cts.Cancel(); return Task.CompletedTask; } };
        var loop = new WorkerLoop(q, [h], Fast with { Concurrency = 2 });
        await loop.RunAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(5, h.Handled.Count);
    }

    [Fact]
    public async Task RunAsync_SurvivesClaimFailures()
    {
        var q = new ThrowingOnceQueue(); using var cts = new CancellationTokenSource();
        var h = new FakeHandler("t") { OnHandle = (_, _) => { cts.Cancel(); return Task.CompletedTask; } };
        await new WorkerLoop(q, [h], Fast).RunAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(h.Handled);
    }

    private sealed class ThrowingOnceQueue : IJobQueue
    {
        private int _calls;
        public Task<ClaimedJob?> ClaimAsync(TimeSpan lease, CancellationToken ct = default)
            => ++_calls == 1 ? throw new InvalidOperationException("БД недоступна") : Task.FromResult<ClaimedJob?>(_calls == 2 ? Job() : null);
        public Task<bool> HeartbeatAsync(ClaimedJob j, TimeSpan lease, CancellationToken ct = default) => Task.FromResult(true);
        public Task<string?> FailAsync(ClaimedJob j, string error, CancellationToken ct = default) => Task.FromResult<string?>("pending");
    }

    [Fact]
    public void Options_HeartbeatMustBeAtMostHalfOfLease()
        => Assert.Throws<ArgumentException>(() => new WorkerLoopOptions(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(6), TimeSpan.FromMilliseconds(100)).Validate());

    [Fact]
    public void Options_FromConfigDefaults_AreValid()
    {
        var o = WorkerLoopOptions.FromSeconds();      // 60 × 2.5 = 150 с аренда, 20 с heartbeat
        Assert.Equal(TimeSpan.FromSeconds(150), o.Lease);
    }

    [Fact]
    public void DuplicateJobTypes_AreRejected()
        => Assert.Throws<ArgumentException>(() => new WorkerLoop(new FakeQueue(), [new FakeHandler("t"), new FakeHandler("t")], Fast));
}
