using Elsa.Common.Multitenancy;
using Elsa.Tenants.Options;
using Microsoft.Extensions.Options;

namespace Elsa.Tenants.Services;

internal sealed class OptionsTenancyStatus(IOptions<TenantsOptions> options) : ITenancyStatus
{
    public bool IsEnabled => options.Value.IsEnabled;
}

internal sealed class InstalledTenancyStatus : ITenancyStatus
{
    public bool IsEnabled => true;
}
