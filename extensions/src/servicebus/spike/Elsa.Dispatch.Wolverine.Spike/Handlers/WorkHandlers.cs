using Elsa.Alterations.Core.Contracts;
using Elsa.Dispatch.Wolverine.Spike.Messages;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Wolverine;

namespace Elsa.Dispatch.Wolverine.Spike.Handlers;

public sealed class DispatchWorkflowDefinitionHandler(TenantHeaderScope tenants, IWorkflowRuntime workflowRuntime)
{
    public async Task Handle(DispatchWorkflowDefinitionMessage message, Envelope envelope, CancellationToken cancellationToken)
    {
        var tenant = await tenants.ResolveAsync(envelope, cancellationToken);
        using var _ = tenants.Apply(tenant);
        var client = await workflowRuntime.CreateClientAsync(message.InstanceId, cancellationToken);
        await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionVersionId(message.DefinitionVersionId)
        }, cancellationToken);
    }
}

public sealed class DispatchWorkflowInstanceHandler(TenantHeaderScope tenants, IWorkflowRuntime workflowRuntime)
{
    public async Task Handle(DispatchWorkflowInstanceMessage message, Envelope envelope, CancellationToken cancellationToken)
    {
        var tenant = await tenants.ResolveAsync(envelope, cancellationToken);
        using var _ = tenants.Apply(tenant);
        var client = await workflowRuntime.CreateClientAsync(message.InstanceId, cancellationToken);
        await client.RunInstanceAsync(new RunWorkflowInstanceRequest
        {
            BookmarkId = message.BookmarkId
        }, cancellationToken);
    }
}

public sealed class DispatchStimulusHandler(TenantHeaderScope tenants, IStimulusSender stimulusSender)
{
    public async Task Handle(DispatchStimulusMessage message, Envelope envelope, CancellationToken cancellationToken)
    {
        var tenant = await tenants.ResolveAsync(envelope, cancellationToken);
        using var _ = tenants.Apply(tenant);
        if (message.StimulusHash is not null)
        {
            await stimulusSender.SendAsync(message.StimulusHash, cancellationToken: cancellationToken);
            return;
        }

        if (message.ActivityTypeName is not null)
        {
            await stimulusSender.SendAsync(message.ActivityTypeName, new object(), cancellationToken: cancellationToken);
            return;
        }

        throw new InvalidOperationException("Either ActivityTypeName or StimulusHash must be specified.");
    }
}

public sealed class RunAlterationJobHandler(TenantHeaderScope tenants, IAlterationJobRunner jobRunner)
{
    public async Task Handle(RunAlterationJobMessage message, Envelope envelope, CancellationToken cancellationToken)
    {
        var tenant = await tenants.ResolveAsync(envelope, cancellationToken);
        using var _ = tenants.Apply(tenant);
        await jobRunner.RunAsync(message.JobId, cancellationToken);
    }
}
