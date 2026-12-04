using Elsa.Common.Multitenancy;
using Wolverine;

namespace Elsa.Dispatch.Wolverine.Spike;

public sealed class TenantHeaderScope(ITenantAccessor tenantAccessor, ITenantFinder tenantFinder)
{
    public async Task<Tenant> ResolveAsync(Envelope envelope, CancellationToken cancellationToken = default)
    {
        var tenantId = envelope.TenantId ?? ReadTenantId(envelope.Headers);
        return await ResolveAsync(tenantId, cancellationToken);
    }

    public async Task<Tenant> ResolveAsync(string? tenantId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            return Tenant.Default;

        return await tenantFinder.FindByIdAsync(tenantId, cancellationToken)
            ?? throw new UnknownTenantException(tenantId);
    }

    public IDisposable Apply(Tenant tenant) => tenantAccessor.PushContext(tenant);

    public static DeliveryOptions Outgoing(ITenantAccessor tenantAccessor)
    {
        var delivery = new DeliveryOptions();
        var tenantId = tenantAccessor.Tenant?.Id ?? tenantAccessor.TenantId;
        if (!string.IsNullOrEmpty(tenantId))
        {
            delivery.TenantId = tenantId;
            delivery.WithHeader(HeaderNames.TenantId, tenantId);
        }

        return delivery;
    }

    private static string? ReadTenantId(IDictionary<string, string?>? headers)
    {
        if (headers is null)
            return null;

        foreach (var pair in headers)
        {
            if (string.Equals(pair.Key, HeaderNames.TenantId, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pair.Value))
                return pair.Value;
        }

        return null;
    }
}
