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
    public async Task RunKeepsTheTenantCarriedByTheLoadedState()
    {
        await using var harness = new WorkflowInstanceTestHarness();
        var observedState = CaptureRunState(harness);
        var state = WorkflowInstanceTestHarness.CreateState();
        state.TenantId = "tenant-a";
        harness.SetupExistingInstance(state, "tenant-a");

        using var timeout = new CancellationTokenSource(TestTimeout);
        Assert.IsType<ProtoRunWorkflowInstanceResponse>(await harness.RunAsync(timeout.Token));

        Assert.NotNull(observedState.Value);
        Assert.Equal("tenant-a", observedState.Value!.TenantId);
    }

    [Fact]
    public async Task RunIfPendingKeepsTheTenantCarriedByTheLoadedState()
    {
        await using var harness = new WorkflowInstanceTestHarness();
        var observedState = CaptureRunState(harness);
        var state = WorkflowInstanceTestHarness.CreateState();
        state.SubStatus = WorkflowSubStatus.Pending;
        state.TenantId = "tenant-a";
        harness.SetupExistingInstance(state, "tenant-a");

        using var timeout = new CancellationTokenSource(TestTimeout);
        await harness.RunIfPendingAsync(null, timeout.Token);

        Assert.NotNull(observedState.Value);
        Assert.Equal("tenant-a", observedState.Value!.TenantId);
    }

    [Fact]
    public async Task CreateAndRunKeepsTheTenantAssignedToTheNewInstance()
    {
        await using var harness = new WorkflowInstanceTestHarness();
        var observedState = CaptureRunState(harness);
        var state = WorkflowInstanceTestHarness.CreateState();

        // The tenant is not set on the state by hand: the harness's manager stub stamps it the way the
        // real factory + manager now do, exercising the first-run restore from a tenant-carrying state.
        harness.SetupNewInstance(state, "tenant-b");

        using var timeout = new CancellationTokenSource(TestTimeout);
        Assert.IsType<ProtoRunWorkflowInstanceResponse>(await harness.CreateAndRunAsync(timeout.Token));

        Assert.NotNull(observedState.Value);
        Assert.Equal("tenant-b", observedState.Value!.TenantId);
    }

    private static StrongBox<WorkflowState?> CaptureRunState(WorkflowInstanceTestHarness harness)
    {
        var observedState = new StrongBox<WorkflowState?>();
        harness.WorkflowRunner
            .Setup(x => x.RunAsync(It.IsAny<WorkflowGraph>(), It.IsAny<WorkflowState>(), It.IsAny<RunWorkflowOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkflowGraph graph, WorkflowState state, RunWorkflowOptions? _, CancellationToken _) =>
            {
                observedState.Value = state;
                return new RunWorkflowResult(null!, state, graph.Workflow, null, Journal.Empty);
            });
        return observedState;
    }
}
