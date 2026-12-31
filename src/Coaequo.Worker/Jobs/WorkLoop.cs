using System.Diagnostics.Metrics;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using DotNetCore.CAP;
using Npgsql;

namespace Coaequo.Worker.Jobs;

internal sealed class WakeupPulse : IDisposable
{
    private readonly SemaphoreSlim pulse=new(0,1);

    internal void Signal()
    {
        try { pulse.Release(); } catch(SemaphoreFullException) { }
    }

    internal Task<bool> WaitAsync(CancellationToken ct) => pulse.WaitAsync(TimeSpan.FromMilliseconds(250),ct);

    public void Dispose() => pulse.Dispose();
}

internal sealed class WorkSubscriber(WakeupPulse pulse) : ICapSubscribe
{
    [CapSubscribe(DurableWorkSignal.Topic,Group="coaequo.worker.wakeup.v1")]
    public Task WakeAsync(DurableWorkSignal.WorkWakeup wakeup)
    {
        pulse.Signal();
        return Task.CompletedTask;
    }
}

internal sealed class WorkLoop(Store store,IWorkScheduler scheduler,WakeupPulse pulse,ILogger<WorkLoop> log) : BackgroundService
{
    private static readonly Meter Meter = new("Coaequo");
    private static readonly Counter<long> Processed = Meter.CreateCounter<long>("coaequo.worker.progress_iterations");
    private static readonly Counter<long> Failures = Meter.CreateCounter<long>("coaequo.worker.observed_failures");

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var readyUntil=DateTimeOffset.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (readyUntil<=DateTimeOffset.UtcNow)
                {
                    if (!await store.ReadyAsync(ct,checkDiscovery:true))
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2),ct);
                        continue;
                    }
                    readyUntil=DateTimeOffset.UtcNow.AddSeconds(2);
                }
                var hadWork=await scheduler.RunOneAsync(ct);
                if (hadWork)
                {
                    Processed.Add(1);
                    continue;
                }
                await pulse.WaitAsync(ct);
            }
            catch(OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch(Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException or ScopeException
                or TargetUnavailableException)
            {
                readyUntil=DateTimeOffset.MinValue;
                Failures.Add(1);
                log.LogWarning("Scoped worker deferred work: {Kind}",ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(1),ct);
            }
        }
    }
}
