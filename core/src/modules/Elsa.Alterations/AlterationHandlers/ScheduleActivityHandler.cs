using Elsa.Alterations.AlterationTypes;
using Elsa.Alterations.Core.Abstractions;
using Elsa.Alterations.Core.Contexts;
using Elsa.Extensions;
using Elsa.Workflows;
using Elsa.Workflows.Signals;
using JetBrains.Annotations;

namespace Elsa.Alterations.AlterationHandlers;

/// <summary>
/// Schedules an activity for execution.
/// </summary>
[UsedImplicitly]
public class ScheduleActivityHandler : AlterationHandlerBase<ScheduleActivity>
{
    /// <inheritdoc />
    protected override async ValueTask HandleAsync(AlterationContext context, ScheduleActivity alteration)
    {
        if (alteration.ActivityInstanceId == null && alteration.ActivityId == null)
        {
            context.Fail("Either ActivityInstanceId or ActivityId must be specified");
            return;
        }

        var workflowExecutionContext = context.WorkflowExecutionContext;

        // Only a faulted instance can be retried; a completed or cancelled instance stays finished.
        if (workflowExecutionContext.Status == WorkflowStatus.Finished && workflowExecutionContext.SubStatus != WorkflowSubStatus.Faulted)
        {
            context.Fail($"Workflow instance is {workflowExecutionContext.SubStatus} and cannot be retried");
            return;
        }

        var existingActivityExecutionContext = GetActivityExecutionContext(context, alteration);

        if (existingActivityExecutionContext != null)
        {
            // Schedule the activity execution context. Only reset the activity and reopen the workflow once the
            // parent accepted the signal, so an unhandled signal leaves the instance finished and faulted.
            var parentContext = existingActivityExecutionContext.ParentActivityExecutionContext;

            if (parentContext == null || !await TryScheduleChildAsync(parentContext, workflowExecutionContext, new ScheduleChildActivity(existingActivityExecutionContext)))
            {
                context.Fail($"Activity execution context {existingActivityExecutionContext.Id} could not be scheduled because no parent activity accepted the schedule signal");
                return;
            }

            // If the activity is in a faulted state, reset it to Running.
            if (existingActivityExecutionContext.Status == ActivityStatus.Faulted)
                existingActivityExecutionContext.TransitionTo(ActivityStatus.Running);

            ReopenFaultedWorkflow(workflowExecutionContext);
            context.Succeed();
            return;
        }

        // Schedule a new activity instance.
        var activityId = alteration.ActivityId;

        if (activityId == null)
        {
            context.Fail("No existing activity execution context was found and no activity ID was specified");
            return;
        }

        var activityNode = workflowExecutionContext.FindNodeByActivityId(activityId);

        if (activityNode == null)
        {
            context.Fail($"Activity with ID {activityId} not found");
            return;
        }

        // Find the parent activity execution context within which to schedule the activity.
        var parentActivityContexts = workflowExecutionContext.ActivityExecutionContexts.Reverse().ToList();

        var parentExecutionContext =
            (from ancestorNode in activityNode.Ancestors()
                from parentActivityContext in parentActivityContexts
                where parentActivityContext.Activity.Id == ancestorNode.Activity.Id
                select parentActivityContext).FirstOrDefault();

        if (parentExecutionContext == null)
        {
            context.Fail($"Could not find parent activity execution context for activity with ID {activityId}");
            return;
        }

        if (!await TryScheduleChildAsync(parentExecutionContext, workflowExecutionContext, new ScheduleChildActivity(activityNode.Activity)))
        {
            context.Fail($"Activity with ID {activityId} could not be scheduled because no parent activity accepted the schedule signal");
            return;
        }

        ReopenFaultedWorkflow(workflowExecutionContext);
        context.Succeed();
    }

    private static async Task<bool> TryScheduleChildAsync(
        ActivityExecutionContext parentContext,
        WorkflowExecutionContext workflowExecutionContext,
        ScheduleChildActivity signal)
    {
        // A custom container may schedule the child without calling StopPropagation, in which case the signal is not
        // reported as claimed even though the work was queued. Compare the scheduler with the snapshot taken for this
        // alteration: earlier alterations in the same plan may already have queued work of their own.
        var scheduledBefore = workflowExecutionContext.Scheduler.List().ToList();

        if (await parentContext.TrySendSignalAsync(signal))
            return true;

        return workflowExecutionContext.Scheduler.List().Any(workItem => !scheduledBefore.Contains(workItem));
    }

    private static void ReopenFaultedWorkflow(WorkflowExecutionContext workflowExecutionContext)
    {
        // Reopen the faulted instance only once this alteration's activity is ready to be scheduled, so a lookup or
        // scheduling failure in this alteration leaves the instance finished and faulted. Earlier alterations in
        // the same plan may already have reopened the instance and scheduled work.
        if (workflowExecutionContext.Status == WorkflowStatus.Finished)
            workflowExecutionContext.TransitionTo(WorkflowSubStatus.Executing);
    }

    private static ActivityExecutionContext? GetActivityExecutionContext(AlterationContext context, ScheduleActivity alteration)
    {
        if (alteration.ActivityInstanceId != null)
            return context.WorkflowExecutionContext.ActivityExecutionContexts.FirstOrDefault(x => x.Id == alteration.ActivityInstanceId);

        return null;
    }
}