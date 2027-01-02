namespace Elsa.Workflows.Runtime;

public interface IBookmarkQueueSignaler
{
    Task AwaitAsync(CancellationToken cancellationToken = default);
    Task TriggerAsync(CancellationToken cancellationToken = default);

    /// <summary>Signals the channel of the given tenant. A null or empty tenant id selects the default tenant.</summary>
    Task TriggerAsync(string? tenantId, CancellationToken cancellationToken = default);
}