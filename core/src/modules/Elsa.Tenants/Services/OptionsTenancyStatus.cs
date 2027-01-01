using Elsa.Common.Multitenancy;
using Elsa.Tenants.Options;
using Microsoft.Extensions.Options;

namespace Elsa.Tenants;

internal sealed class OptionsTenancyStatus(IOptions<TenantsOptions> options) : ITenancyStatus
{
    public bool IsEnabled => options.Value.IsEnabled;
}
