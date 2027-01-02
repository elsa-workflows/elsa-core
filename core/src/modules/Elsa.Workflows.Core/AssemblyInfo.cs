using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Elsa.Workflows.Runtime")]
[assembly: InternalsVisibleTo("Elsa.Workflows.Runtime.UnitTests")]
// HttpEndpoint finishes a rejected trigger with WorkflowExecutionContext.TransitionTo, the same call Finish uses.
[assembly: InternalsVisibleTo("Elsa.Http")]
// Alterations reopens a faulted workflow with WorkflowExecutionContext.TransitionTo when retrying an activity.
[assembly: InternalsVisibleTo("Elsa.Alterations")]
