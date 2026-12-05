using System.Runtime.CompilerServices;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.Runtime.ProtoActor.UnitTests.Fixtures;
using Elsa.Workflows.State;
using Moq;
using Proto.Cluster;
using ProtoRunWorkflowInstanceResponse = Elsa.Workflows.Runtime.ProtoActor.ProtoBuf.RunWorkflowInstanceResponse;

namespace Elsa.Workflows.Runtime.ProtoActor.UnitTests.Actors;

public class WorkflowInstanceTenantTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task RunRestoresTheTenantOfTheLoadedInstance()
    {
        await using var harness = new WorkflowInstanceTestHarness();
        var observedOptions = CaptureRunOptions(harness);
        harness.SetupExistingInstance(WorkflowInstanceTestHarness.CreateState(), "tenant-a");

        using var timeout = new CancellationTokenSource(TestTimeout);
        Assert.IsType<ProtoRunWorkflowInstanceResponse>(await harness.RunAsync(timeout.Token));

        Assert.NotNull(observedOptions.Value);
        Assert.Equal("tenant-a", observedOptions.Value!.TenantId);
    }

    [Fact]
    public async Task RunIfPendingRestoresTheTenantOfTheLoadedInstance()
    {
        await using var harness = new WorkflowInstanceTestHarness();
        var observedOptions = CaptureRunOptions(harness);
        var state = WorkflowInstanceTestHarness.CreateState();
        state.SubStatus = WorkflowSubStatus.Pending;
        harness.SetupExistingInstance(state, "tenant-a");

        using var timeout = new CancellationTokenSource(TestTimeout);
        await harness.RunIfPendingAsync(null, timeout.Token);

        Assert.NotNull(observedOptions.Value);
        Assert.Equal("tenant-a", observedOptions.Value!.TenantId);
    }

    [Fact]
    public async Task CreateAndRunUsesTheTenantAssignedToTheNewInstance()
    {
        await using var harness = new WorkflowInstanceTestHarness();
        var observedOptions = CaptureRunOptions(harness);
        harness.SetupNewInstance(WorkflowInstanceTestHarness.CreateState(), "tenant-b");

        using var timeout = new CancellationTokenSource(TestTimeout);
        Assert.IsType<ProtoRunWorkflowInstanceResponse>(await harness.CreateAndRunAsync(timeout.Token));

        Assert.NotNull(observedOptions.Value);
        Assert.Equal("tenant-b", observedOptions.Value!.TenantId);
    }

    private static StrongBox<RunWorkflowOptions?> CaptureRunOptions(WorkflowInstanceTestHarness harness)
    {
        var observedOptions = new StrongBox<RunWorkflowOptions?>();
        harness.WorkflowRunner
            .Setup(x => x.RunAsync(It.IsAny<WorkflowGraph>(), It.IsAny<WorkflowState>(), It.IsAny<RunWorkflowOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkflowGraph graph, WorkflowState state, RunWorkflowOptions? options, CancellationToken _) =>
            {
                observedOptions.Value = options;
                return new RunWorkflowResult(null!, state, graph.Workflow, null, Journal.Empty);
            });
        return observedOptions;
    }
}
