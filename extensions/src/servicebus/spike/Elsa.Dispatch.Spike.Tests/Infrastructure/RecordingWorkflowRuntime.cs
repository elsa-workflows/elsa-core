using Elsa.Common.Multitenancy;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Matches;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.Runtime.Parameters;
using Elsa.Workflows.Runtime.Params;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Results;
using Elsa.Workflows.State;

namespace Elsa.Dispatch.Spike.Tests.Infrastructure;

public sealed class RecordingWorkflowRuntime(DispatchProbe probe, string nodeId, ITenantAccessor tenantAccessor) : IWorkflowRuntime
{
    public ValueTask<IWorkflowClient> CreateClientAsync(CancellationToken cancellationToken = default) =>
        CreateClientAsync(Guid.NewGuid().ToString("N"), cancellationToken);

    public ValueTask<IWorkflowClient> CreateClientAsync(string? workflowInstanceId, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IWorkflowClient>(new RecordingWorkflowClient(probe, nodeId, workflowInstanceId ?? Guid.NewGuid().ToString("N"), tenantAccessor));

    public Task<CanStartWorkflowResult> CanStartWorkflowAsync(string definitionId, StartWorkflowRuntimeParams? options = default) => throw new NotSupportedException();
    public Task<WorkflowExecutionResult> StartWorkflowAsync(string definitionId, StartWorkflowRuntimeParams? options = default) => throw new NotSupportedException();
    public Task<ICollection<WorkflowExecutionResult>> StartWorkflowsAsync(string activityTypeName, object bookmarkPayload, TriggerWorkflowsOptions? options = default) => throw new NotSupportedException();
    public Task<WorkflowExecutionResult?> TryStartWorkflowAsync(string definitionId, StartWorkflowRuntimeParams? options = default) => throw new NotSupportedException();
    public Task<WorkflowExecutionResult?> ResumeWorkflowAsync(string workflowInstanceId, ResumeWorkflowRuntimeParams? options = default) => throw new NotSupportedException();
    public Task<ICollection<WorkflowExecutionResult>> ResumeWorkflowsAsync(string activityTypeName, object bookmarkPayload, TriggerWorkflowsOptions? options = default) => throw new NotSupportedException();
    public Task<TriggerWorkflowsResult> TriggerWorkflowsAsync(string activityTypeName, object bookmarkPayload, TriggerWorkflowsOptions? options = default) => throw new NotSupportedException();
    public Task<WorkflowExecutionResult> ExecuteWorkflowAsync(WorkflowMatch match, ExecuteWorkflowParams? options = default) => throw new NotSupportedException();
    public Task<CancellationResult> CancelWorkflowAsync(string workflowInstanceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IEnumerable<WorkflowMatch>> FindWorkflowsAsync(WorkflowsFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<WorkflowState?> ExportWorkflowStateAsync(string workflowInstanceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task ImportWorkflowStateAsync(WorkflowState workflowState, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task UpdateBookmarkAsync(StoredBookmark bookmark, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<long> CountRunningWorkflowsAsync(CountRunningWorkflowsRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

public sealed class RecordingWorkflowClient(DispatchProbe probe, string nodeId, string instanceId, ITenantAccessor tenantAccessor) : IWorkflowClient
{
    public string WorkflowInstanceId { get; } = instanceId;

    public Task<CreateWorkflowInstanceResponse> CreateInstanceAsync(CreateWorkflowInstanceRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new CreateWorkflowInstanceResponse());

    public async Task<RunWorkflowInstanceResponse> RunInstanceAsync(RunWorkflowInstanceRequest request, CancellationToken cancellationToken = default)
    {
        await probe.ExecuteAsync(nodeId, "instance", WorkflowInstanceId, tenantAccessor, cancellationToken);
        return new RunWorkflowInstanceResponse { WorkflowInstanceId = WorkflowInstanceId };
    }

    public async Task<RunWorkflowInstanceResponse> CreateAndRunInstanceAsync(CreateAndRunWorkflowInstanceRequest request, CancellationToken cancellationToken = default)
    {
        var workId = WorkflowInstanceId;
        await probe.ExecuteAsync(nodeId, "definition", workId, tenantAccessor, cancellationToken);
        return new RunWorkflowInstanceResponse { WorkflowInstanceId = workId };
    }

    public Task CancelAsync(CancellationToken cancellationToken = default)
    {
        probe.RecordCancel(nodeId, WorkflowInstanceId, tenantAccessor);
        return Task.CompletedTask;
    }

    public Task<WorkflowState> ExportStateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task ImportStateAsync(WorkflowState workflowState, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<bool> InstanceExistsAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    public Task<bool> DeleteAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
}
