using Elsa.Workflows.CommitStates;
using Elsa.Workflows.Runtime.Middleware.Workflows;
using Elsa.Workflows.State;
using IExecutionCycleRegistry = Elsa.Workflows.Runtime.IExecutionCycleRegistry;

namespace Elsa.Workflows.Runtime.Services;

/// <summary>
/// Compatibility decorator for the default commit handler. Commits are checkpoints and do not end an
/// execution attempt; its <see cref="WorkflowExecutionScope"/> owns execution-cycle cleanup. Commits of a cycle that a
/// host-stop drain interrupted are dropped.
/// </summary>
public sealed class ExecutionCycleAwareCommitStateHandler : ICommitStateHandler
{
    private readonly DefaultCommitStateHandler _inner;

    public ExecutionCycleAwareCommitStateHandler(DefaultCommitStateHandler inner) => _inner = inner;

    /// <inheritdoc />
    public Task CommitAsync(WorkflowExecutionContext workflowExecutionContext, CancellationToken cancellationToken = default) =>
        IsInterrupted(workflowExecutionContext) ? Task.CompletedTask : _inner.CommitAsync(workflowExecutionContext, cancellationToken);

    /// <inheritdoc />
    public Task CommitAsync(WorkflowExecutionContext workflowExecutionContext, WorkflowState workflowState, CancellationToken cancellationToken = default) =>
        IsInterrupted(workflowExecutionContext) ? Task.CompletedTask : _inner.CommitAsync(workflowExecutionContext, workflowState, cancellationToken);

    // Once a host-stop drain has persisted the instance for the next start, the cycle it cut off must not overwrite that.
    // An inline child has its own execution-cycle handle. If that handle was not interrupted but the parent cycle was
    // (the parent Cancel() linked into the child), drop the child's commit so it is not stored as Cancelled.
    // Dispatched children share ParentWorkflowInstanceId but are not linked through ParentExecutionToken; their commits are kept.
    private static bool IsInterrupted(WorkflowExecutionContext context)
    {
        if (context.TransientProperties.TryGetValue(ExecutionCycleTrackingMiddleware.ExecutionCycleHandleKey, out var value) && value is ExecutionCycleHandle { IsInterrupted: true })
        {
            return true;
        }

        if (!IsInlineLinked(context) || context.ParentWorkflowInstanceId is not { } parentId)
        {
            return false;
        }

        var registry = context.GetService<IExecutionCycleRegistry>();
        if (registry is null)
        {
            return false;
        }

        foreach (var cycle in registry.ListActiveCycles())
        {
            if (cycle.WorkflowInstanceId == parentId && cycle.IsInterrupted)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInlineLinked(WorkflowExecutionContext context)
    {
        return context.TransientProperties.TryGetValue(WorkflowExecutionContext.LinkedToParentExecutionKey, out var value)
            && value is true;
    }
}
