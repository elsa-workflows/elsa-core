using Elsa.Common.Multitenancy;
using Elsa.Workflows.Exceptions;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Commands;
using Elsa.Workflows.Runtime.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Scheduling.Tasks;

/// <summary>
/// A task that runs a workflow.
/// </summary>
public class RunWorkflowTask : ITask
{
    private readonly ScheduleNewWorkflowInstanceRequest _request;

    /// <summary>
    /// Initializes a new instance of the <see cref="RunWorkflowTask"/> class.
    /// </summary>
    public RunWorkflowTask(ScheduleNewWorkflowInstanceRequest request)
    {
        _request = request;
    }

    /// <inheritdoc />
    public async ValueTask ExecuteAsync(TaskExecutionContext context)
    {
        var workflowRuntime = context.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
        var workflowClient = await workflowRuntime.CreateClientAsync();
        var request = new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = _request.WorkflowDefinitionHandle,
            TriggerActivityId = _request.TriggerActivityId,
            Input = _request.Input,
            Variables = _request.Variables,
            Properties = _request.Properties,
            ParentId = _request.ParentId,
            CorrelationId = _request.CorrelationId
        };

        try
        {
            await workflowClient.CreateAndRunInstanceAsync(request);
        }
        catch (FaultException ex) when (ex.Code == RuntimeFaultCodes.TenantExecutionLimitExceeded)
        {
            // The schedule is spent, so dropping this start would lose a one-off occurrence for good
            // and silently skip a recurring one. Defer the same start as a background dispatch
            // instead; it retries until a slot frees up, like a scheduled resume.
            var tenantAccessor = context.ServiceProvider.GetService<ITenantAccessor>();
            var tenantExecutionTracker = context.ServiceProvider.GetService<ITenantExecutionTracker>();
            var serviceScopeFactory = context.ServiceProvider.GetService<IServiceScopeFactory>();
            if (tenantAccessor == null || tenantExecutionTracker == null || serviceScopeFactory == null)
                throw;

            var logger = context.ServiceProvider.GetRequiredService<ILogger<RunWorkflowTask>>();
            var tenantId = tenantAccessor.TenantId.NormalizeTenantId();
            logger.LogDebug(ex, "Tenant {TenantId} is at its concurrency limit; deferring scheduled start of workflow definition {WorkflowDefinitionHandle}", tenantId, _request.WorkflowDefinitionHandle);
            TenantLimitDeferredDispatch.Defer(
                new DispatchCreateAndRunWorkflowCommand(request),
                tenantId, serviceScopeFactory, tenantExecutionTracker, logger,
                context.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System);
        }
    }
}
