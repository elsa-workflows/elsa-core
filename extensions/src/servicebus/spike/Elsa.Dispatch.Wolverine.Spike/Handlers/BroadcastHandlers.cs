using Elsa.Caching;
using Elsa.Dispatch.Wolverine.Spike.Messages;
using Elsa.Dispatch.Wolverine.Spike.Services;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Runtime;
using Wolverine;

namespace Elsa.Dispatch.Wolverine.Spike.Handlers;

public sealed class CancelWorkflowHandler(TenantHeaderScope tenants, IWorkflowRuntime workflowRuntime)
{
    public async Task Handle(CancelWorkflowMessage message, Envelope envelope, CancellationToken cancellationToken)
    {
        var tenant = await tenants.ResolveAsync(envelope, cancellationToken);
        using var _ = tenants.Apply(tenant);
        var client = await workflowRuntime.CreateClientAsync(message.WorkflowInstanceId, cancellationToken);
        await client.CancelAsync(cancellationToken);
    }
}

public sealed class TriggerChangeTokenSignalHandler(TenantHeaderScope tenants, IChangeTokenSignalInvoker invoker)
{
    public async Task Handle(TriggerChangeTokenSignalMessage message, Envelope envelope, CancellationToken cancellationToken)
    {
        var tenant = await tenants.ResolveAsync(envelope, cancellationToken);
        using var _ = tenants.Apply(tenant);
        await invoker.TriggerTokenAsync(message.Key, cancellationToken);
    }
}

public sealed class WorkflowDefinitionPublishedHandler(TenantHeaderScope tenants, IWorkflowDefinitionActivityRegistryUpdater registry)
{
    public async Task Handle(WorkflowDefinitionPublishedMessage message, Envelope envelope, CancellationToken cancellationToken)
    {
        var tenant = await tenants.ResolveAsync(envelope, cancellationToken);
        using var _ = tenants.Apply(tenant);
        AmbientBroadcastScope.IsConsuming = true;
        try
        {
            await registry.AddToRegistry(message.DefinitionVersionId, cancellationToken);
        }
        finally
        {
            AmbientBroadcastScope.IsConsuming = false;
        }
    }
}
