using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Elsa.Http")]
[assembly: InternalsVisibleTo("Elsa.Workflows.Runtime.UnitTests")]
[assembly: InternalsVisibleTo("Elsa.Persistence.EFCore.UnitTests")]
[assembly: InternalsVisibleTo("Elsa.Alterations")]
// Not granted to Elsa.Workflows.IntegrationTests or Elsa.Alterations.IntegrationTests: those assemblies
// construct Event("name") and InternalsVisibleTo makes Event(string?, int?) visible, which is CS0121.

// A BPMN call activity is a waiting DispatchWorkflow, and the BPMN host reads how its child ended to route a failed call.
[assembly: InternalsVisibleTo("Elsa.Bpmn")]
