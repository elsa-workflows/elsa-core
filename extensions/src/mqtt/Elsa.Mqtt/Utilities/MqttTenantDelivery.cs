using Elsa.Common.Multitenancy;

namespace Elsa.Mqtt.Utilities;

/// <summary>
/// Decides which tenant, if any, should receive an MQTT message when several bindings match the topic.
/// </summary>
internal static class MqttTenantDelivery
{
    /// <summary>
    /// Returns the tenant ID that should receive the message, or <c>null</c> when the message must not be delivered.
    /// A returned empty string means the default tenant.
    /// </summary>
    public static string? ResolveOwner(
        string topic,
        IEnumerable<string?> matchingBindingTenantIds,
        IDictionary<string, string> topicTenantMappings)
    {
        var mappedTenants = topicTenantMappings
            .Where(pair => MqttTopicMatcher.IsMatch(pair.Key, topic))
            .Select(pair => Normalize(pair.Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (mappedTenants.Count > 1)
            return null;

        if (mappedTenants.Count == 1)
            return mappedTenants[0];

        var bindingTenants = matchingBindingTenantIds
            .Select(Normalize)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return bindingTenants.Count == 1 ? bindingTenants[0] : null;
    }

    public static bool BelongsToTenant(string? bindingTenantId, string? ownerTenantId) =>
        string.Equals(Normalize(bindingTenantId), Normalize(ownerTenantId), StringComparison.Ordinal);

    public static string Normalize(string? tenantId) => tenantId ?? string.Empty;

    /// <summary>
    /// A concrete stored tenant ID owns the binding. Null, empty, and agnostic ('*') records fall back to the ambient tenant.
    /// </summary>
    public static string OwnerTenantId(string? storedTenantId, string? ambientTenantId) =>
        string.IsNullOrEmpty(storedTenantId) || storedTenantId == Tenant.AgnosticTenantId
            ? ambientTenantId ?? string.Empty
            : storedTenantId;

    /// <summary>
    /// Pushes the bound tenant when it differs from the ambient tenant, including restoring the default tenant.
    /// When they already match, returns null so the caller leaves the ambient context unchanged.
    /// </summary>
    public static IDisposable? RestoreIfNeeded(ITenantAccessor? accessor, Tenant? bound)
    {
        if (accessor == null)
            return null;

        if (string.Equals(accessor.TenantId, Normalize(bound?.Id), StringComparison.Ordinal))
            return null;

        return accessor.PushContext(bound ?? Tenant.Default);
    }
}
