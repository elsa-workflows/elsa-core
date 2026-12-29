using Elsa.Common.Multitenancy;

namespace Elsa.Mqtt.Utilities;

/// <summary>
/// Decides which tenant, if any, should receive an MQTT message when several bindings match the topic.
/// </summary>
internal static class MqttTenantDelivery
{
    /// <summary>
    /// Returns the tenant ID that should receive the message, or <c>null</c> when the message must not be delivered.
    /// A returned empty string means the default tenant. Never returns the agnostic ('*') tenant ID.
    /// </summary>
    public static string? ResolveOwner(
        string topic,
        IEnumerable<string?> matchingBindingTenantIds,
        IDictionary<string, string> topicTenantMappings,
        bool tenancyEnabled = false,
        bool allowUnmappedSoleListener = false)
    {
        var mappedTenants = topicTenantMappings
            .Where(pair => MqttTopicMatcher.IsMatch(pair.Key, topic))
            .Select(pair => Normalize(pair.Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (mappedTenants.Count > 1)
            return null;

        if (mappedTenants.Count == 1)
            return IsShared(mappedTenants[0]) ? null : mappedTenants[0];

        if (tenancyEnabled && !allowUnmappedSoleListener)
            return null;

        var bindingTenants = matchingBindingTenantIds
            .Select(Normalize)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (bindingTenants.Count != 1)
            return null;

        return IsShared(bindingTenants[0]) ? null : bindingTenants[0];
    }

    public static bool BelongsToTenant(string? bindingTenantId, string? ownerTenantId)
    {
        if (IsShared(bindingTenantId))
            return !IsShared(ownerTenantId);

        return string.Equals(Normalize(bindingTenantId), Normalize(ownerTenantId), StringComparison.Ordinal);
    }

    public static string Normalize(string? tenantId) => tenantId ?? string.Empty;

    public static bool IsShared(string? tenantId) => tenantId == Tenant.AgnosticTenantId;

    /// <summary>
    /// When tenancy is off, stored IDs are ignored. When it is on, a concrete stored ID (including '*') owns the binding;
    /// null and empty records fall back to the ambient tenant.
    /// </summary>
    public static string OwnerTenantId(string? storedTenantId, string? ambientTenantId, bool tenancyEnabled = true)
    {
        if (!tenancyEnabled)
            return ambientTenantId ?? string.Empty;

        if (string.IsNullOrEmpty(storedTenantId))
            return ambientTenantId ?? string.Empty;

        return storedTenantId;
    }

    public static bool BindingBelongsToStoppingTenant(string? bindingTenantId, string? stoppingTenantId)
    {
        if (IsShared(stoppingTenantId))
            return IsShared(bindingTenantId);

        return !IsShared(bindingTenantId) && BelongsToTenant(bindingTenantId, stoppingTenantId);
    }

    /// <summary>
    /// Pushes the bound tenant when it differs from the ambient tenant, including restoring the default tenant.
    /// When they already match, returns null so the caller leaves the ambient context unchanged.
    /// </summary>
    public static IDisposable? RestoreIfNeeded(ITenantAccessor? accessor, Tenant? bound)
    {
        if (accessor == null)
            return null;

        if (IsShared(bound?.Id))
            bound = Tenant.Default;

        if (string.Equals(accessor.TenantId, Normalize(bound?.Id), StringComparison.Ordinal))
            return null;

        return accessor.PushContext(bound ?? Tenant.Default);
    }
}
