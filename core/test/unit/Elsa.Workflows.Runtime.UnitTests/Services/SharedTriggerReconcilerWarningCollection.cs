namespace Elsa.Workflows.Runtime.UnitTests.Services;

/// <summary>
/// xUnit collection for the test classes that can reach the once-per-process warning of
/// <see cref="TriggerIndexer.AsSharedTriggerReconciler"/> through a non-reconciling <see cref="ITriggerIndexer"/>.
/// Members of this collection run sequentially, so no other test can consume the warning between the
/// warning test's reset and its assertion.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SharedTriggerReconcilerWarningCollection
{
    public const string Name = "SharedTriggerReconcilerWarning";
}
