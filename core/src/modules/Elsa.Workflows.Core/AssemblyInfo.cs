using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Elsa.Workflows.Runtime")]
// HttpEndpoint finishes a rejected trigger with WorkflowExecutionContext.TransitionTo, the same call Finish uses.
[assembly: InternalsVisibleTo("Elsa.Http")]
