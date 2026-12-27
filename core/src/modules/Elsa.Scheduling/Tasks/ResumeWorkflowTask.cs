using Elsa.Common.Multitenancy;
using Elsa.Workflows.Exceptions;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Commands;
using Elsa.Workflows.Runtime.Exceptions;
using Elsa.Workflows.Runtime.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Scheduling.Tasks;

/// <summary>
/// A task that resumes a workflow.
/// </summary>
public class ResumeWorkflowTask(ScheduleExistingWorkflowInstanceRequest request) : ITask
{
    /// <inheritdoc />
    public async ValueTask ExecuteAsync(TaskExecutionContext context)
    {
        var cancellationToken = context.CancellationToken;
        var workflowRuntime = context.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
        var logger = context.ServiceProvider.GetRequiredService<ILogger<ResumeWorkflowTask>>();

        try
        {
            var workflowClient = await workflowRuntime.CreateClientAsync(request.WorkflowInstanceId, cancellationToken);
            var runWorkflowInstanceRequest = new RunWorkflowInstanceRequest
            {
                Input = request.Input,
                Properties = request.Properties,
                ActivityHandle = request.ActivityHandle,
                BookmarkId = request.BookmarkId
            };
            await workflowClient.RunInstanceAsync(runWorkflowInstanceRequest, cancellationToken);
        }
        catch (FaultException ex) when (ex.Code == RuntimeFaultCodes.TenantExecutionLimitExceeded)
        {
            // The timer is spent, so dropping this resume would leave the instance suspended forever.
            // Defer the same resume as a background dispatch instead; it retries until a slot frees up.
            var tenantAccessor = context.ServiceProvider.GetService<ITenantAccessor>();
            var tenantExecutionTracker = context.ServiceProvider.GetService<ITenantExecutionTracker>();
            var serviceScopeFactory = context.ServiceProvider.GetService<IServiceScopeFactory>();
            if (tenantAccessor == null || tenantExecutionTracker == null || serviceScopeFactory == null)
                throw;

            var tenantId = tenantAccessor.TenantId.NormalizeTenantId();
            logger.LogDebug(ex, "Tenant {TenantId} is at its concurrency limit; deferring scheduled resume of workflow instance {WorkflowInstanceId}", tenantId, request.WorkflowInstanceId);
            TenantLimitDeferredDispatch.Defer(
                new DispatchWorkflowInstanceCommand(request.WorkflowInstanceId)
                {
                    BookmarkId = request.BookmarkId,
                    ActivityHandle = request.ActivityHandle,
                    Input = request.Input,
                    Properties = request.Properties
                },
                tenantId, serviceScopeFactory, tenantExecutionTracker, logger,
                context.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System);
        }
        catch (WorkflowInstanceNotFoundException ex)
        {
            logger.LogWarning(
                "Scheduled workflow instance {WorkflowInstanceId} no longer exists and was likely deleted. Skipping execution.",
                ex.InstanceId);
        }
    }
}