using InterviewForge.Infrastructure.Worker;
using Microsoft.Extensions.Hosting;

internal sealed class WorkerHostedService(WorkerLoop worker, Reconciler reconciler, ReconcilerOptions options, ILogger<WorkerHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var workerTask = worker.RunAsync(stoppingToken);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await reconciler.RunOnceAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { logger.LogError(ex, "Reconciler iteration failed"); }
                await Task.Delay(options.Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        await workerTask;
    }
}
