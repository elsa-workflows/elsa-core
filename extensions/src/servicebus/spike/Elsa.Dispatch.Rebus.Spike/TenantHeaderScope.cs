using Elsa.Common.Multitenancy;

namespace Elsa.Dispatch.Rebus.Spike;

public sealed class TenantHeaderScope(ITenantAccessor tenantAccessor, ITenantFinder tenantFinder)
{
    public async Task<Tenant> ResolveAsync(IDictionary<string, string> headers, CancellationToken cancellationToken = default) =>
        await ResolveAsync(ReadTenantId(headers), cancellationToken);

    public async Task<Tenant> ResolveAsync(string? tenantId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            return Tenant.Default;

        return await tenantFinder.FindByIdAsync(tenantId, cancellationToken)
            ?? throw new UnknownTenantException(tenantId);
    }

    public IDisposable Apply(Tenant tenant) => tenantAccessor.PushContext(tenant);

    public static Dictionary<string, string> OutgoingHeaders(ITenantAccessor tenantAccessor)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var tenantId = tenantAccessor.Tenant?.Id ?? tenantAccessor.TenantId;
        if (!string.IsNullOrEmpty(tenantId))
            headers[HeaderNames.TenantId] = tenantId;
        return headers;
    }

    internal static string? ReadTenantId(IDictionary<string, string> headers)
    {
        foreach (var pair in headers)
        {
            if (string.Equals(pair.Key, HeaderNames.TenantId, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pair.Value))
                return pair.Value;
        }

        return null;
    }
}
