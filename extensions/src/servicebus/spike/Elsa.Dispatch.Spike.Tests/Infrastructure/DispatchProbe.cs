using System.Collections.Concurrent;
using Elsa.Common.Multitenancy;

namespace Elsa.Dispatch.Spike.Tests.Infrastructure;

public sealed class DispatchProbe
{
    private readonly ConcurrentDictionary<string, List<WorkRecord>> _attempts = new();
    private readonly ConcurrentDictionary<string, List<WorkRecord>> _completions = new();
    private readonly ConcurrentDictionary<string, List<WorkRecord>> _cancels = new();
    private readonly ConcurrentDictionary<string, List<string>> _registry = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _signals = new();
    private readonly ConcurrentDictionary<string, byte> _cancelled = new();
    private readonly TaskCompletionSource _firstHoldEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _holdReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _holdEntries;

    public string? LastHoldNodeId { get; private set; }
    public int ErrorQueueCount => _errorQueue.Count;
    private readonly ConcurrentBag<string> _errorQueue = [];

    public Task WaitHoldEnteredAsync() => DispatchTimeouts.WaitAsync(_firstHoldEntered, because: "Handler did not enter the mid-handler hold.");

    public void ReleaseHold() => _holdReleased.TrySetResult();

    public void RecordErrorQueue(string payload) => _errorQueue.Add(payload);

    public Task WaitErrorQueueAsync()
    {
        var tcs = Signal("error-queue");
        if (ErrorQueueCount > 0)
            tcs.TrySetResult();
        return DispatchTimeouts.WaitAsync(tcs, because: "Message did not land on the error queue.");
    }

    public void NotifyErrorQueue() => Signal("error-queue").TrySetResult();

    public async Task ExecuteAsync(string nodeId, string kind, string workId, ITenantAccessor tenantAccessor, CancellationToken cancellationToken)
    {
        var tenantId = tenantAccessor.Tenant?.Id ?? Tenant.DefaultTenantId;
        var attempt = new WorkRecord(nodeId, kind, workId, tenantId, DateTimeOffset.UtcNow);
        Add(_attempts, Key(kind, workId), attempt);
        Signal($"attempt:{kind}:{workId}").TrySetResult();

        if (workId.StartsWith("throw:", StringComparison.Ordinal))
            throw new InvalidOperationException("Configured handler failure.");

        if (workId.StartsWith("hold:", StringComparison.Ordinal))
        {
            if (Interlocked.Increment(ref _holdEntries) == 1)
            {
                LastHoldNodeId = nodeId;
                _firstHoldEntered.TrySetResult();
                await _holdReleased.Task.WaitAsync(cancellationToken);
            }
        }

        if (_cancelled.ContainsKey(workId))
            return;

        var completion = new WorkRecord(nodeId, kind, workId, tenantId, DateTimeOffset.UtcNow);
        Add(_completions, Key(kind, workId), completion);
        Signal($"done:{kind}:{workId}").TrySetResult();
    }

    public void RecordCancel(string nodeId, string workId, ITenantAccessor tenantAccessor)
    {
        var tenantId = tenantAccessor.Tenant?.Id ?? Tenant.DefaultTenantId;
        _cancelled[workId] = 0;
        Add(_cancels, workId, new WorkRecord(nodeId, "cancel", workId, tenantId, DateTimeOffset.UtcNow));
        Signal($"cancel:{workId}").TrySetResult();
        _holdReleased.TrySetResult();
    }

    public void RecordRegistry(string nodeId, string definitionVersionId)
    {
        _registry.AddOrUpdate(nodeId, _ => [definitionVersionId], (_, list) =>
        {
            lock (list)
                list.Add(definitionVersionId);
            return list;
        });
        Signal($"registry:{nodeId}:{definitionVersionId}").TrySetResult();
    }

    public Task WaitAttemptAsync(string kind, string workId) =>
        DispatchTimeouts.WaitAsync(Signal($"attempt:{kind}:{workId}"), because: $"No handler attempt for {kind}/{workId}.");

    public Task WaitCompletedAsync(string kind, string workId) =>
        DispatchTimeouts.WaitAsync(Signal($"done:{kind}:{workId}"), because: $"Work {kind}/{workId} did not complete.");

    public Task WaitCancelledAsync(string workId) =>
        DispatchTimeouts.WaitAsync(Signal($"cancel:{workId}"), because: $"Instance {workId} was not cancelled.");

    public Task WaitRegistryAsync(string nodeId, string definitionVersionId) =>
        DispatchTimeouts.WaitAsync(Signal($"registry:{nodeId}:{definitionVersionId}"), because: $"Node {nodeId} did not refresh definition {definitionVersionId}.");

    public int AttemptCount(string kind, string workId) => Count(_attempts, Key(kind, workId));

    public int CompletionCount(string kind, string workId) => Count(_completions, Key(kind, workId));

    public WorkRecord LastAttempt(string kind, string workId) => Peek(_attempts, Key(kind, workId));

    public WorkRecord LastCompletion(string kind, string workId) => Peek(_completions, Key(kind, workId));

    public IReadOnlyList<string> Registry(string nodeId) =>
        _registry.TryGetValue(nodeId, out var list) ? list.ToArray() : [];

    public bool IsCancelled(string workId) => _cancelled.ContainsKey(workId);

    private static string Key(string kind, string workId) => $"{kind}:{workId}";

    private TaskCompletionSource Signal(string key) =>
        _signals.GetOrAdd(key, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    private static void Add(ConcurrentDictionary<string, List<WorkRecord>> map, string key, WorkRecord record)
    {
        map.AddOrUpdate(key, _ => [record], (_, list) =>
        {
            lock (list)
                list.Add(record);
            return list;
        });
    }

    private static int Count(ConcurrentDictionary<string, List<WorkRecord>> map, string key) =>
        map.TryGetValue(key, out var list) ? list.Count : 0;

    private static WorkRecord Peek(ConcurrentDictionary<string, List<WorkRecord>> map, string key)
    {
        if (!map.TryGetValue(key, out var list) || list.Count == 0)
            throw new InvalidOperationException($"No records for {key}.");
        lock (list)
            return list[^1];
    }
}
