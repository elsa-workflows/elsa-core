using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Elsa.Workflows.Runtime")]
// Cancel() re-entrancy coverage registers on ExecutionCancellationToken.
[assembly: InternalsVisibleTo("Elsa.Workflows.Core.UnitTests")]
// HttpEndpoint finishes a rejected trigger with WorkflowExecutionContext.TransitionTo, the same call Finish uses.
[assembly: InternalsVisibleTo("Elsa.Http")]
// Alterations reopens a faulted workflow with WorkflowExecutionContext.TransitionTo when retrying an activity.
[assembly: InternalsVisibleTo("Elsa.Alterations")]
