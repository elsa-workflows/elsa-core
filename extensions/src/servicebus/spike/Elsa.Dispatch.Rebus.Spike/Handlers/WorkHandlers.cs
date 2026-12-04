using Elsa.Alterations.Core.Contracts;
using Elsa.Dispatch.Rebus.Spike.Messages;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Rebus.Extensions;
using Rebus.Handlers;
using Rebus.Pipeline;

namespace Elsa.Dispatch.Rebus.Spike.Handlers;

public sealed class DispatchWorkflowDefinitionHandler(IWorkflowRuntime workflowRuntime) : IHandleMessages<DispatchWorkflowDefinitionMessage>
{
    public async Task Handle(DispatchWorkflowDefinitionMessage message)
    {
        var client = await workflowRuntime.CreateClientAsync(message.InstanceId);
        await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionVersionId(message.DefinitionVersionId)
        });
    }
}

public sealed class DispatchWorkflowInstanceHandler(IWorkflowRuntime workflowRuntime) : IHandleMessages<DispatchWorkflowInstanceMessage>
{
    public async Task Handle(DispatchWorkflowInstanceMessage message)
    {
        var client = await workflowRuntime.CreateClientAsync(message.InstanceId);
        await client.RunInstanceAsync(new RunWorkflowInstanceRequest
        {
            BookmarkId = message.BookmarkId
        });
    }
}

public sealed class DispatchStimulusHandler(IStimulusSender stimulusSender) : IHandleMessages<DispatchStimulusMessage>
{
    public async Task Handle(DispatchStimulusMessage message)
    {
        if (message.StimulusHash is not null)
        {
            await stimulusSender.SendAsync(message.StimulusHash);
            return;
        }

        if (message.ActivityTypeName is not null)
        {
            await stimulusSender.SendAsync(message.ActivityTypeName, new object());
            return;
        }

        throw new InvalidOperationException("Either ActivityTypeName or StimulusHash must be specified.");
    }
}

public sealed class RunAlterationJobHandler(IAlterationJobRunner jobRunner) : IHandleMessages<RunAlterationJobMessage>
{
    public Task Handle(RunAlterationJobMessage message) =>
        jobRunner.RunAsync(message.JobId, MessageContext.Current?.GetCancellationToken() ?? CancellationToken.None);
}
