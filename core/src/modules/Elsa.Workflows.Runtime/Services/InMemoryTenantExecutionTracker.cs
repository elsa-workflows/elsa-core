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
    public ValueTask<IDisposable> AcquireExecutionSlotAsync(string tenantId, int? maxConcurrentInstances, CancellationToken cancellationToken = default)
    {
        var state = GetOrAddState(tenantId);

        lock (state.Lock)
        {
            if (maxConcurrentInstances == null || state.Running < maxConcurrentInstances.Value)
            {
                state.Running++;
                return ValueTask.FromResult<IDisposable>(new ExecutionLease(this, state));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var waiter = new Waiter(maxConcurrentInstances.Value);
            waiter.Node = state.Waiters.AddLast(waiter);

            if (cancellationToken.CanBeCanceled)
            {
                waiter.Registration = cancellationToken.Register(() =>
                {
                    bool removed;

                    lock (state.Lock)
                    {
                        removed = waiter.Node?.List != null;

                        if (removed)
                            state.Waiters.Remove(waiter.Node!);
                    }

                    // Only cancel when this callback dequeued the waiter. If a release already admitted it,
                    // the lease is on its way and cancelling here would leak the slot.
                    if (removed)
                        waiter.Completion.TrySetCanceled(cancellationToken);
                });
            }

            return new ValueTask<IDisposable>(waiter.Completion.Task);
        }
    }

    /// <inheritdoc />
    public TenantExecutionCounts GetCounts(string tenantId)
    {
        if (!_tenants.TryGetValue(tenantId, out var state))
            return new TenantExecutionCounts(0, 0, 0);

        lock (state.Lock)
            return new TenantExecutionCounts(state.Queued, state.Running, state.Waiters.Count);
    }

    private TenantState GetOrAddState(string tenantId) => _tenants.GetOrAdd(tenantId, _ => new TenantState());

    private void ReleaseExecutionSlot(TenantState state)
    {
        List<Waiter> admitted = [];

        lock (state.Lock)
        {
            state.Running--;

            // Admit waiters in arrival order while capacity allows. A waiter whose limit was raised by a
            // configuration change after it started waiting keeps its original limit, so also check later
            // waiters: one with a higher limit may fit even when the head of the queue does not.
            var node = state.Waiters.First;

            while (node != null)
            {
                var next = node.Next;
                var waiter = node.Value;

                if (state.Running < waiter.MaxConcurrentInstances)
                {
                    state.Waiters.Remove(node);
                    state.Running++;
                    admitted.Add(waiter);
                }

                node = next;
            }
        }

        foreach (var waiter in admitted)
        {
            waiter.Registration.Dispose();
            var lease = new ExecutionLease(this, state);

            if (!waiter.Completion.TrySetResult(lease))
                lease.Dispose();
        }
    }

    private sealed class TenantState
    {
        public object Lock { get; } = new();
        public int Queued { get; set; }
        public int Running { get; set; }
        public LinkedList<Waiter> Waiters { get; } = new();
    }

    private sealed class Waiter(int maxConcurrentInstances)
    {
        public int MaxConcurrentInstances { get; } = maxConcurrentInstances;
        public TaskCompletionSource<IDisposable> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Waiter>? Node { get; set; }
        public CancellationTokenRegistration Registration { get; set; }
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
