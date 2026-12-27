using Elsa.Agents.Persistence.Contracts;
using Elsa.Common.Multitenancy;
using Elsa.Expressions.Contracts;
using Elsa.Expressions.Extensions;
using Elsa.Extensions;
using Elsa.Tenants.Options;
using Elsa.Workflows;
using Elsa.Workflows.Models;
using Humanizer;
using JetBrains.Annotations;
using Microsoft.Extensions.Options;

namespace Elsa.Agents.Activities.ActivityProviders;

/// <summary>
/// Provides activities for each registered agent.
/// </summary>
[UsedImplicitly]
public class AgentActivityProvider : IActivityProvider
{
    private readonly IKernelConfigProvider _kernelConfigProvider;
    private readonly IActivityDescriber _activityDescriber;
    private readonly IWellKnownTypeRegistry _wellKnownTypeRegistry;
    private readonly IAgentStore? _agentStore;
    private readonly ITenantAccessor? _tenantAccessor;
    private readonly IOptions<TenantsOptions>? _tenantsOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="AgentActivityProvider"/> class.
    /// Descriptors are tenant-agnostic.
    /// </summary>
    public AgentActivityProvider(
        IKernelConfigProvider kernelConfigProvider,
        IActivityDescriber activityDescriber,
        IWellKnownTypeRegistry wellKnownTypeRegistry
    ) : this(kernelConfigProvider, activityDescriber, wellKnownTypeRegistry, null, null, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AgentActivityProvider"/> class.
    /// Descriptors are stamped with the tenant they were loaded for only when tenant filtering is enabled and
    /// <paramref name="agentStore"/> scopes its agents to the current tenant, so a refresh or clear for one tenant
    /// only replaces or clears that tenant's agent activities. Stores that share their agents across tenants
    /// (such as the built-in in-memory store) keep tenant-agnostic descriptors, so a change made in one tenant
    /// applies to every tenant.
    /// </summary>
    public AgentActivityProvider(
        IKernelConfigProvider kernelConfigProvider,
        IActivityDescriber activityDescriber,
        IWellKnownTypeRegistry wellKnownTypeRegistry,
        IAgentStore? agentStore,
        ITenantAccessor? tenantAccessor,
        IOptions<TenantsOptions>? tenantsOptions
    )
    {
        _kernelConfigProvider = kernelConfigProvider;
        _activityDescriber = activityDescriber;
        _wellKnownTypeRegistry = wellKnownTypeRegistry;
        _agentStore = agentStore;
        _tenantAccessor = tenantAccessor;
        _tenantsOptions = tenantsOptions;
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<ActivityDescriptor>> GetDescriptorsAsync(CancellationToken cancellationToken = default)
    {
        var kernelConfig = await _kernelConfigProvider.GetKernelConfigAsync(cancellationToken);
        var activityDescriptors = new List<ActivityDescriptor>();
        var tenantId = GetDescriptorTenantId();

        // Add descriptors for individual agents
        foreach (var kvp in kernelConfig.Agents)
        {
            var agentConfig = kvp.Value;
            var descriptor = await CreateAgentActivityDescriptor(agentConfig, tenantId, cancellationToken);
            activityDescriptors.Add(descriptor);
        }

        return activityDescriptors;
    }

    private string? GetDescriptorTenantId()
    {
        // A store shared across tenants lists the same agents for every tenant, so the descriptors must stay
        // tenant-agnostic; otherwise each tenant caches its own copy and a delete in one tenant leaves the other
        // tenants' copies behind.
        var tenantFilteringEnabled = _tenantsOptions?.Value.IsEnabled == true;
        return tenantFilteringEnabled && _agentStore is ITenantScopedAgentStore
            ? _tenantAccessor?.TenantId.NormalizeTenantId()
            : null;
    }

    private async Task<ActivityDescriptor> CreateAgentActivityDescriptor(AgentConfig agentConfig, string? tenantId, CancellationToken cancellationToken)
    {
        var activityDescriptor = await _activityDescriber.DescribeActivityAsync(typeof(AgentActivity), cancellationToken);
        activityDescriptor.TenantId = tenantId;
        var functionName = string.IsNullOrWhiteSpace(agentConfig.FunctionName) ? agentConfig.Name : agentConfig.FunctionName;
        var activityTypeName = $"Elsa.Agents.{activityDescriptor.Name.Pascalize()}.{functionName.Pascalize()}";
        activityDescriptor.Name = functionName.Pascalize();
        activityDescriptor.TypeName = activityTypeName;
        activityDescriptor.Description = agentConfig.Description;
        activityDescriptor.DisplayName = functionName.Humanize().Transform(To.TitleCase);
        activityDescriptor.IsBrowsable = true;
        activityDescriptor.Category = "Agents";
        activityDescriptor.Kind = ActivityKind.Task;
        activityDescriptor.RunAsynchronously = true;
        activityDescriptor.ClrType = typeof(AgentActivity);

        activityDescriptor.Constructor = context =>
        {
            var result = context.CreateActivity<AgentActivity>();
            var activity = result.Activity;
            activity.Type = activityTypeName;
            activity.AgentName = agentConfig.Name;
            activity.RunAsynchronously = true;
            return result;
        };

        activityDescriptor.Inputs.Clear();

        foreach (var inputVariable in agentConfig.InputVariables)
        {
            var inputName = inputVariable.Name;
            var inputType = inputVariable.Type == null! ? "object" : inputVariable.Type;
            var nakedInputType = _wellKnownTypeRegistry.GetTypeOrDefault(inputType);
            var inputDescriptor = new InputDescriptor
            {
                Name = inputVariable.Name,
                DisplayName = inputVariable.Name.Humanize(),
                Description = inputVariable.Description,
                Type = nakedInputType,
                ValueGetter = activity => activity.SyntheticProperties.GetValueOrDefault(inputName),
                ValueSetter = (activity, value) => activity.SyntheticProperties[inputName] = value!,
                IsSynthetic = true,
                IsWrapped = true,
                UIHint = ActivityDescriber.GetUIHint(nakedInputType)
            };
            activityDescriptor.Inputs.Add(inputDescriptor);
        }

        activityDescriptor.Outputs.Clear();
        var outputVariable = agentConfig.OutputVariable;
        var outputType = outputVariable.Type == null! ? "object" : outputVariable.Type;
        var nakedOutputType = _wellKnownTypeRegistry.GetTypeOrDefault(outputType);
        var outputName = "Output";
        var outputDescriptor = new OutputDescriptor
        {
            Name = outputName,
            Description = agentConfig.OutputVariable.Description,
            Type = nakedOutputType,
            IsSynthetic = true,
            ValueGetter = activity => activity.SyntheticProperties.GetValueOrDefault(outputName),
            ValueSetter = (activity, value) => activity.SyntheticProperties[outputName] = value!,
        };
        activityDescriptor.Outputs.Add(outputDescriptor);

        return activityDescriptor;
    }
}