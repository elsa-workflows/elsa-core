namespace Elsa.Dispatch.Wolverine.Spike;

/// <summary>
/// Thrown when a message names a tenant that is not in the catalog. Not retried; the message goes to the error queue.
/// </summary>
public sealed class UnknownTenantException(string tenantId) : Exception($"Unknown tenant '{tenantId}'.")
{
    public string TenantId { get; } = tenantId;
}
