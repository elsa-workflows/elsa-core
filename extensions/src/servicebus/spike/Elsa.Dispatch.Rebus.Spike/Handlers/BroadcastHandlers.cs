using Elsa.Caching;
using Elsa.Dispatch.Rebus.Spike.Messages;
using Elsa.Dispatch.Rebus.Spike.Services;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Runtime;
using Rebus.Handlers;

namespace Elsa.Dispatch.Rebus.Spike.Handlers;

public sealed class CancelWorkflowHandler(IWorkflowRuntime workflowRuntime) : IHandleMessages<CancelWorkflowMessage>
{
    public async Task Handle(CancelWorkflowMessage message)
    {
        var client = await workflowRuntime.CreateClientAsync(message.WorkflowInstanceId);
        await client.CancelAsync();
    }
}

public sealed class TriggerChangeTokenSignalHandler(IChangeTokenSignalInvoker invoker) : IHandleMessages<TriggerChangeTokenSignalMessage>
{
    public Task Handle(TriggerChangeTokenSignalMessage message) => invoker.TriggerTokenAsync(message.Key).AsTask();
}

public sealed class WorkflowDefinitionPublishedHandler(IWorkflowDefinitionActivityRegistryUpdater registry) : IHandleMessages<WorkflowDefinitionPublishedMessage>
{
    public async Task Handle(WorkflowDefinitionPublishedMessage message)
    {
        AmbientBroadcastScope.IsConsuming = true;
        try
        {
            await registry.AddToRegistry(message.DefinitionVersionId);
        }
        finally
        {
            AmbientBroadcastScope.IsConsuming = false;
        }
    }
}
