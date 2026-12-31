namespace Coaequo.TargetSimulator;

internal enum FaultMode
{
    CommitThenDisconnect,
    HoldBeforeCommit,
    HoldBeforeCommitThenDisconnect,
    HoldAfterCommitThenDisconnect,
    CommitHiddenThenDisconnect,
    RejectBeforeCommit
}

internal sealed class FaultScenario(FaultMode mode)
{
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _taken;
    private int _complete;

    public Guid Id { get; } = Guid.NewGuid();
    public FaultMode Mode { get; } = mode;
    public TaskCompletionSource BeforeCommit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource AfterCommit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Complete => Volatile.Read(ref _complete) != 0;

    public bool Take() => Interlocked.CompareExchange(ref _taken, 1, 0) == 0;
    public void Finish() => Volatile.Write(ref _complete, 1);
    public void Release() => _release.TrySetResult();
    public Task WaitForReleaseAsync(CancellationToken ct) => _release.Task.WaitAsync(TimeSpan.FromSeconds(45), ct);
}

internal sealed class FaultScenarioController
{
    private const int MaximumScenarios = 256;
    private readonly Lock _mutex = new();
    private readonly Dictionary<(Guid NamespaceId, string Identity), FaultScenario> _scenarios = [];

    public FaultScenario? Arm(TargetNamespace ns, string identity, FaultMode mode)
    {
        lock (_mutex)
        {
            var key = (ns.Id, identity);
            if (_scenarios.TryGetValue(key, out var previous) && !previous.Complete)
                return null;
            if (_scenarios.Count >= MaximumScenarios && previous is null)
            {
                foreach (var completed in _scenarios.Where(entry => entry.Value.Complete).Select(entry => entry.Key).ToArray())
                    _scenarios.Remove(completed);
                if (_scenarios.Count >= MaximumScenarios)
                    return null;
            }

            return _scenarios[key] = new FaultScenario(mode);
        }
    }

    public FaultScenario? Take(TargetNamespace ns, string identity)
    {
        lock (_mutex)
            return _scenarios.TryGetValue((ns.Id, identity), out var scenario) && scenario.Take() ? scenario : null;
    }

    public FaultScenario? Find(TargetNamespace ns, string identity, Guid id)
    {
        lock (_mutex)
            return _scenarios.TryGetValue((ns.Id, identity), out var scenario) && scenario.Id == id ? scenario : null;
    }
}
