namespace Elsa.Dispatch.Spike.Tests.Infrastructure;

public static class DispatchTimeouts
{
    public static readonly TimeSpan Default = TimeSpan.FromSeconds(30);

    public static async Task WaitAsync(TaskCompletionSource tcs, TimeSpan? timeout = null, string? because = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? Default);
        await using var _ = cts.Token.Register(() =>
            tcs.TrySetException(new TimeoutException(because ?? "Timed out waiting for a dispatch signal.")));
        await tcs.Task;
    }

    public static async Task<T> WaitAsync<T>(TaskCompletionSource<T> tcs, TimeSpan? timeout = null, string? because = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? Default);
        await using var _ = cts.Token.Register(() =>
            tcs.TrySetException(new TimeoutException(because ?? "Timed out waiting for a dispatch signal.")));
        return await tcs.Task;
    }
}
