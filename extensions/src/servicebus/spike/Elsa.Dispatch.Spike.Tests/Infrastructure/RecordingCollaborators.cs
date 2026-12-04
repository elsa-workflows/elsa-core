using Elsa.Alterations.Core.Contracts;
using Elsa.Alterations.Core.Entities;
using Elsa.Alterations.Core.Enums;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Results;

namespace Elsa.Dispatch.Spike.Tests.Infrastructure;

public sealed class RecordingStimulusSender(DispatchProbe probe, string nodeId, ITenantAccessor tenantAccessor) : IStimulusSender
{
    public async Task<SendStimulusResult> SendAsync(string activityTypeName, object stimulus, StimulusMetadata? metadata = null, CancellationToken cancellationToken = default)
    {
        var workId = metadata?.BookmarkId ?? activityTypeName;
        await probe.ExecuteAsync(nodeId, "stimulus", workId, tenantAccessor, cancellationToken);
        return new SendStimulusResult([]);
    }

    public async Task<SendStimulusResult> SendAsync(string stimulusHash, StimulusMetadata? metadata = null, CancellationToken cancellationToken = default)
    {
        await probe.ExecuteAsync(nodeId, "stimulus", stimulusHash, tenantAccessor, cancellationToken);
        return new SendStimulusResult([]);
    }
}

public sealed class RecordingAlterationJobRunner(DispatchProbe probe, string nodeId, ITenantAccessor tenantAccessor) : IAlterationJobRunner
{
    public async Task<AlterationJob> RunAsync(string jobId, CancellationToken cancellationToken = default)
    {
        await probe.ExecuteAsync(nodeId, "alteration", jobId, tenantAccessor, cancellationToken);
        return new AlterationJob { Id = jobId, Status = AlterationJobStatus.Completed };
    }
}

public sealed class RecordingRegistryUpdater(DispatchProbe probe, string nodeId) : IWorkflowDefinitionActivityRegistryUpdater
{
    public Task AddToRegistry(string workflowDefinitionVersionId, CancellationToken cancellationToken = default)
    {
        probe.RecordRegistry(nodeId, workflowDefinitionVersionId);
        return Task.CompletedTask;
    }

    public void RemoveDefinitionFromRegistry(string workflowDefinitionId)
    {
    }

    public void RemoveDefinitionVersionFromRegistry(string workflowDefinitionVersionId)
    {
    }
}

public sealed class SpikeTenantsProvider : ITenantsProvider
{
    public const string TenantX = "tenant-x";

    private readonly Tenant[] _tenants =
    [
        Tenant.Default,
        new() { Id = TenantX, Name = "Tenant X" }
    ];

    public Task<IEnumerable<Tenant>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IEnumerable<Tenant>>(_tenants);

    public Task<Tenant?> FindAsync(TenantFilter filter, CancellationToken cancellationToken = default) =>
        Task.FromResult(filter.Apply(_tenants.AsQueryable()).FirstOrDefault());
}
