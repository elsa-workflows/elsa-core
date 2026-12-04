using System.Collections.Concurrent;
using Rebus.Retry;

namespace Elsa.Dispatch.Rebus.Spike;

/// <summary>
/// Process-wide error tracker so competing Rebus endpoints in the same process share delivery counts.
/// Rebus' default in-mem tracker is per bus instance, which over-retries when two nodes compete.
/// Multi-machine deployments would still need a distributed tracker; that is a documented limitation.
/// </summary>
internal sealed class SharedDeliveryErrorTracker : IErrorTracker
{
    public static readonly SharedDeliveryErrorTracker Instance = new();

    private readonly ConcurrentDictionary<string, Tracked> _errors = new();
    private int _maxDeliveryAttempts = 5;

    public int MaxDeliveryAttempts
    {
        get => Volatile.Read(ref _maxDeliveryAttempts);
        set => Volatile.Write(ref _maxDeliveryAttempts, value);
    }

    public Task RegisterError(string messageId, Exception exception)
    {
        var tracked = _errors.GetOrAdd(messageId, _ => new Tracked());
        lock (tracked)
            tracked.Exceptions.Add(ExceptionInfo.FromException(exception));
        return Task.CompletedTask;
    }

    public Task CleanUp(string messageId)
    {
        _errors.TryRemove(messageId, out _);
        return Task.CompletedTask;
    }

    public Task<bool> HasFailedTooManyTimes(string messageId)
    {
        if (!_errors.TryGetValue(messageId, out var tracked))
            return Task.FromResult(false);

        lock (tracked)
            return Task.FromResult(tracked.Final || tracked.Exceptions.Count >= MaxDeliveryAttempts);
    }

    public Task<string> GetFullErrorDescription(string messageId)
    {
        if (!_errors.TryGetValue(messageId, out var tracked))
            return Task.FromResult(string.Empty);

        lock (tracked)
            return Task.FromResult(string.Join(Environment.NewLine, tracked.Exceptions.Select(e => $"{e.Time:o} {e.Type}: {e.Message}")));
    }

    public Task<IReadOnlyList<ExceptionInfo>> GetExceptions(string messageId)
    {
        if (!_errors.TryGetValue(messageId, out var tracked))
            return Task.FromResult<IReadOnlyList<ExceptionInfo>>([]);

        lock (tracked)
            return Task.FromResult<IReadOnlyList<ExceptionInfo>>(tracked.Exceptions.ToArray());
    }

    public Task MarkAsFinal(string messageId)
    {
        var tracked = _errors.GetOrAdd(messageId, _ => new Tracked());
        lock (tracked)
            tracked.Final = true;
        return Task.CompletedTask;
    }

    private sealed class Tracked
    {
        public List<ExceptionInfo> Exceptions { get; } = [];
        public bool Final { get; set; }
    }
}
