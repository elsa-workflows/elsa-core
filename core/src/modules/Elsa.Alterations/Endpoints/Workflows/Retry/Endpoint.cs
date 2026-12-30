using Elsa.Authorization;
using Elsa.Abstractions;
using Elsa.Alterations.AlterationTypes;
using Elsa.Alterations.Core.Contracts;
using Elsa.Alterations.Core.Results;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Contracts;
using Elsa.Workflows.Runtime.Requests;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;

namespace Elsa.Alterations.Endpoints.Workflows.Retry;

/// <summary>
/// Retries the specified workflow instances.
/// </summary>
[PublicAPI]
public class Retry : ElsaEndpoint<Request, Response>
{
    private readonly IAlterationRunner _alterationRunner;
    private readonly IWorkflowDispatcher _workflowDispatcher;
    private readonly IWorkflowInstanceStore _workflowInstanceStore;

    /// <inheritdoc />
    public Retry(IAlterationRunner alterationRunner, IWorkflowDispatcher workflowDispatcher, IWorkflowInstanceStore workflowInstanceStore)
    {
        _alterationRunner = alterationRunner;
        _workflowDispatcher = workflowDispatcher;
        _workflowInstanceStore = workflowInstanceStore;
    }

    /// <inheritdoc />
    public override void Configure()
    {
        Routes("/alterations/workflows/retry");
        Verbs(FastEndpoints.Http.GET, FastEndpoints.Http.POST);
        RequirePermission(Elsa.Alterations.Permissions.AlterationPermissions.Alterations, CoreVerbs.Execute);
    }

    /// <inheritdoc />
    public override async Task HandleAsync(Request request, CancellationToken cancellationToken)
    {
        var allResults = new List<RunAlterationsResult>();
        
        // Load each workflow instance.
        var workflowInstances = (await _workflowInstanceStore.FindManyAsync(new WorkflowInstanceFilter { Ids = request.WorkflowInstanceIds }, cancellationToken)).ToList();

        foreach (var workflowInstance in workflowInstances)
        {
            // Setup an alteration plan for this instance's faulted activities.
            var alterations = CreateAlterations(request, workflowInstance);
            
            // Run the plan against this instance only.
            var results = await _alterationRunner.RunAsync([workflowInstance.Id], alterations, cancellationToken);

            // Report why nothing was scheduled when the plan is empty, so callers can tell "nothing to retry"
            // from an unexplained unsuccessful result.
            if (alterations.Count == 0)
            {
                foreach (var result in results)
                    result.Log.Add("No retryable incidents were found for this workflow instance.", LogLevel.Error);
            }

            allResults.AddRange(results);
            
            // Schedule updated workflow only when the alteration succeeded and scheduled work can resume.
            foreach (var result in results.Where(x => x is { IsSuccessful: true, WorkflowHasScheduledWork: true }))
                await _workflowDispatcher.DispatchAsync(new DispatchWorkflowInstanceRequest(result.WorkflowInstanceId), cancellationToken: cancellationToken);
        }
        
        // Write response.
        var response = new Response(allResults);
        await Send.OkAsync(response, cancellationToken);
    }

    private static List<IAlteration> CreateAlterations(Request request, WorkflowInstance workflowInstance)
    {
        // If activity IDs are explicitly specified, use them.
        if (request.ActivityIds?.Any() == true)
            return request.ActivityIds.Select(activityId => (IAlteration)new ScheduleActivity { ActivityId = activityId }).ToList();

        // Otherwise, retry every activity that raised an incident. Prefer the incident's activity instance ID so the
        // faulted execution is scheduled again instead of a new instance of the activity; fall back to the activity ID
        // for incidents recorded without an activity instance ID. Incidents remain in the workflow state after a
        // successful retry while completed execution contexts are not persisted, so skip an incident whose execution
        // context is no longer present and faulted.
        var state = workflowInstance.WorkflowState;
        return state.Incidents
            .Where(incident => incident.ActivityInstanceId == null || state.ActivityExecutionContexts.Any(x => x.Id == incident.ActivityInstanceId && x.Status == ActivityStatus.Faulted))
            .Select(incident => incident.ActivityInstanceId != null
                ? new ScheduleActivity { ActivityInstanceId = incident.ActivityInstanceId }
                : new ScheduleActivity { ActivityId = incident.ActivityId })
            .DistinctBy(alteration => (alteration.ActivityInstanceId, alteration.ActivityId))
            .Cast<IAlteration>()
            .ToList();
    }
}
