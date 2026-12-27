using Elsa.Mediator.Contracts;
using Elsa.Mediator.Models;
using Elsa.Workflows.Runtime.Messages;

namespace Elsa.Workflows.Runtime.Commands;

/// <summary>
/// Creates and runs a workflow instance from a full <see cref="CreateAndRunWorkflowInstanceRequest"/>.
/// Used to defer a scheduled (timer/cron) start that was rejected at the tenant concurrency limit,
/// preserving the definition handle exactly as scheduled.
/// </summary>
internal class DispatchCreateAndRunWorkflowCommand(CreateAndRunWorkflowInstanceRequest request) : ICommand<Unit>
{
    public CreateAndRunWorkflowInstanceRequest Request { get; } = request;
}
