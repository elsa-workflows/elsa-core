using System.Collections.Concurrent;

namespace Elsa.Workflows.Runtime;

/// <summary>
/// In-memory <see cref="ITenantExecutionTracker"/>. Counts live in this process only and are lost on restart,
/// which matches the queued and executing work they describe.
/// </summary>
public class InMemoryTenantExecutionTracker : ITenantExecutionTracker
{
    private readonly ConcurrentDictionary<string, TenantState> _tenants = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public bool TryAcquireQueueSlot(string tenantId, int? maxQueueDepth)
    {
        var state = GetOrAddState(tenantId);
        lock (state.Lock)
        {
            if (maxQueueDepth is { } limit && state.Queued >= limit)
                return false;
            state.Queued++;
            return true;
        }
    }

    /// <inheritdoc />
    public void ReleaseQueueSlot(string tenantId)
    {
        if (!_tenants.TryGetValue(tenantId, out var state))
            return;
        lock (state.Lock)
        {
            if (state.Queued > 0)
                state.Queued--;
        }
    }

    /// <inheritdoc />
    public bool TryAcquireExecutionSlot(string tenantId, int? maxConcurrentInstances, out IDisposable? lease)
    {
        var state = GetOrAddState(tenantId);
        lock (state.Lock)
        {
            if (maxConcurrentInstances is { } limit && state.Running >= limit)
            {
                lease = null;
                return false;
            }
            state.Running++;
            lease = new ExecutionLease(this, state);
            return true;
        }
    }

    /// <inheritdoc />
    public TenantExecutionCounts GetCounts(string tenantId)
    {
        if (!_tenants.TryGetValue(tenantId, out var state))
            return new TenantExecutionCounts(0, 0);
        lock (state.Lock)
            return new TenantExecutionCounts(state.Queued, state.Running);
    }

    private TenantState GetOrAddState(string tenantId) => _tenants.GetOrAdd(tenantId, _ => new TenantState());

    private void ReleaseExecutionSlot(TenantState state)
    {
        lock (state.Lock)
            state.Running--;
    }

    private sealed class TenantState
    {
        public object Lock { get; } = new();
        public int Queued { get; set; }
        public int Running { get; set; }
    }

    private sealed class ExecutionLease(InMemoryTenantExecutionTracker tracker, TenantState state) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                tracker.ReleaseExecutionSlot(state);
        }
    }
}
