using InterviewForge.Infrastructure.Queue;

namespace InterviewForge.Infrastructure.Worker;

/// <param name="Lease">срок аренды задания (config: AiTimeoutSeconds × LeaseMultiplierOfAiTimeout)</param>
/// <param name="Heartbeat">период продления аренды (config: HeartbeatSeconds); должен быть заметно меньше Lease</param>
/// <param name="Poll">пауза при пустой очереди (config: PollIntervalMilliseconds), с джиттером</param>
/// <param name="Concurrency">число параллельных циклов claim → handler в одном процессе</param>
public record WorkerLoopOptions(TimeSpan Lease, TimeSpan Heartbeat, TimeSpan Poll, int Concurrency = 1)
{
    public static WorkerLoopOptions FromSeconds(double aiTimeoutSeconds = 60, double leaseMultiplier = 2.5, double heartbeatSeconds = 20,
        double pollMilliseconds = 500, int concurrency = 1)
    {
        var o = new WorkerLoopOptions(TimeSpan.FromSeconds(aiTimeoutSeconds * leaseMultiplier), TimeSpan.FromSeconds(heartbeatSeconds),
            TimeSpan.FromMilliseconds(pollMilliseconds), concurrency);
        o.Validate();
        return o;
    }

    public void Validate()
    {
        if (Concurrency < 1) throw new ArgumentException("Concurrency должен быть ≥ 1");
        if (Heartbeat <= TimeSpan.Zero || Poll <= TimeSpan.Zero) throw new ArgumentException("Heartbeat и Poll должны быть > 0");
        if (Heartbeat * 2 > Lease) throw new ArgumentException("Heartbeat должен быть не больше половины Lease, иначе одна пропущенная отправка теряет аренду");
    }
}

/// <summary>
/// Цикл Worker (ТЗ §11.4–11.7, §12): claim → handler → Fail / dead-letter, фоновый heartbeat аренды, диспетчер по IJobHandler.JobType.
/// Правила:
///  • handler сам фиксирует итог (fenced Succeed/Defer) в своей транзакции; исключение = фактическая ошибка попытки → FailAsync (attempts+1, backoff);
///  • FailAsync вернул "dead" → сразу запускается HandleDeadAsync; если он упал — handled_at остаётся NULL и задание подберёт Reconciler (§11.7);
///  • claim вернул задание в статусе dead (просроченная аренда исчерпала попытки, P3) → выполнять нельзя, только HandleDeadAsync;
///  • heartbeat вернул «аренда потеряна» → токен handler'а отменяется, Fail НЕ вызывается (задание уже принадлежит другому);
///  • остановка процесса (ct) не делает Fail: аренда истечёт, задание подхватит другой Worker (attempts+1 по P3).
/// НЕ компилировалось с реальным Npgsql — поведение цикла проверено tools/worker_loop_check (фейковая очередь и фейковые обработчики).
/// </summary>
public class WorkerLoop
{
    private const int MaxErrorLength = 2000;

    private readonly IJobQueue _queue;
    private readonly IReadOnlyDictionary<string, IJobHandler> _handlers;
    private readonly WorkerLoopOptions _o;
    private readonly Action<string, Exception?> _log;

    public WorkerLoop(IJobQueue queue, IEnumerable<IJobHandler> handlers, WorkerLoopOptions options, Action<string, Exception?>? log = null)
    {
        options.Validate();
        _queue = queue;
        _handlers = handlers.ToDictionary(h => h.JobType);      // дубликат JobType = ошибка конфигурации
        _o = options;
        _log = log ?? ((_, _) => { });
    }

    public Task RunAsync(CancellationToken ct)
        => Task.WhenAll(Enumerable.Range(0, _o.Concurrency).Select(_ => Task.Run(() => LoopAsync(ct), CancellationToken.None)));

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            ClaimedJob? job = null;
            try { job = await _queue.ClaimAsync(_o.Lease, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { _log("Захват задания не удался (БД недоступна?), повтор после паузы", ex); }

            if (job is null)
            {
                try { await Task.Delay(TimeSpan.FromMilliseconds(_o.Poll.TotalMilliseconds * (0.5 + Random.Shared.NextDouble())), ct); }
                catch (OperationCanceledException) { return; }
                continue;
            }
            try { await ProcessAsync(job, ct); }
            catch (Exception ex) { _log($"Необработанная ошибка при обработке задания {job.Id} ({job.JobType})", ex); }      // цикл не должен падать
        }
    }

    /// <summary>Обработка одного уже захваченного задания (открыт для тестов).</summary>
    public async Task ProcessAsync(ClaimedJob job, CancellationToken ct)
    {
        if (!_handlers.TryGetValue(job.JobType, out var handler))
        {
            // Незнакомый тип: честная ошибка попытки; в итоге задание станет dead без handled_at — это видно Reconciler/алертам.
            _log($"Нет обработчика для типа '{job.JobType}' (задание {job.Id})", null);
            if (!job.IsDead) await TryFailAsync(null, job, new InvalidOperationException($"Нет обработчика для типа {job.JobType}"));
            return;
        }
        if (job.IsDead) { await RunDeadAsync(handler, job); return; }

        using var leaseLost = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var heartbeatStop = new CancellationTokenSource();
        var heartbeat = HeartbeatAsync(job, leaseLost, heartbeatStop.Token);
        try
        {
            await handler.HandleAsync(job, leaseLost.Token);
        }
        catch (OperationCanceledException) when (leaseLost.IsCancellationRequested)
        {
            // потеря аренды или остановка процесса: Fail не вызываем (см. правила в описании класса)
            _log($"Задание {job.Id} ({job.JobType}) прервано: аренда потеряна или Worker останавливается", null);
        }
        catch (Exception ex)
        {
            await TryFailAsync(handler, job, ex);
        }
        finally
        {
            heartbeatStop.Cancel();
            await heartbeat;
        }
    }

    private async Task TryFailAsync(IJobHandler? handler, ClaimedJob job, Exception ex)
    {
        string? status;
        try
        {
            var message = $"{ex.GetType().Name}: {ex.Message}";
            if (message.Length > MaxErrorLength) message = message[..MaxErrorLength];
            status = await _queue.FailAsync(job, message, CancellationToken.None);       // бухгалтерия завершается даже при остановке
        }
        catch (Exception e) { _log($"Не удалось зафиксировать ошибку задания {job.Id}; аренда истечёт сама", e); return; }

        if (status == "dead" && handler is not null) await RunDeadAsync(handler, job with { Status = "dead" });
        // status == "pending": будет повтор после backoff; null: аренда потеряна — задание уже не наше
    }

    private async Task RunDeadAsync(IJobHandler handler, ClaimedJob job)
    {
        try { await handler.HandleDeadAsync(job, CancellationToken.None); }
        catch (Exception ex) { _log($"Dead-letter handler задания {job.Id} ({job.JobType}) упал; handled_at не поставлен — подберёт Reconciler", ex); }
    }

    private async Task HeartbeatAsync(ClaimedJob job, CancellationTokenSource leaseLost, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_o.Heartbeat, stop);
                try
                {
                    if (!await _queue.HeartbeatAsync(job, _o.Lease, stop)) { leaseLost.Cancel(); return; }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _log($"Heartbeat задания {job.Id} не удался, повтор на следующем тике", ex); }     // временный сбой БД
            }
        }
        catch (OperationCanceledException) { }       // штатная остановка heartbeat после завершения handler
    }
}
