using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Spike.Tests.Infrastructure;
using Elsa.Workflows.Runtime.Requests;
using Microsoft.Extensions.Primitives;

namespace Elsa.Dispatch.Spike.Tests;

/// <summary>
/// Delivery is AT-LEAST-ONCE. The bus does not collapse duplicates; Elsa instance/bookmark
/// idempotency does. Cases 1, 2 and 4 assert the handler runs exactly once when no node fails.
/// Case 8 (node stopped mid-handler) asserts redelivery and that the work completes.
/// </summary>
[Collection(RabbitMqCollection.Name)]
public abstract class DistributedDispatchContractTests(RabbitMqFixture rabbit)
{
    protected abstract ConfigureDispatchAdapter ConfigureAdapter { get; }

    protected abstract Task PublishDefinitionPublishedAsync(ElsaNode node, string definitionVersionId);

    protected Task<DistributedDispatchHarness> StartNodesAsync() =>
        DistributedDispatchHarness.StartAsync(rabbit, ConfigureAdapter);

    [Fact]
    public async Task WorkflowDispatcher_definition_and_instance_run_once_when_no_node_fails()
    {
        await using var nodes = await StartNodesAsync();

        var definitionId = Guid.NewGuid().ToString("N");
        await nodes.A.WorkflowDispatcher.DispatchAsync(new DispatchWorkflowDefinitionRequest("def") { InstanceId = definitionId }, null);
        await WaitOnceWhenNoFailureAsync(nodes, "definition", definitionId, async sentinel =>
        {
            await nodes.A.WorkflowDispatcher.DispatchAsync(new DispatchWorkflowDefinitionRequest("def") { InstanceId = sentinel }, null);
        });

        var instanceId = Guid.NewGuid().ToString("N");
        await nodes.B.WorkflowDispatcher.DispatchAsync(new DispatchWorkflowInstanceRequest(instanceId), null);
        await WaitOnceWhenNoFailureAsync(nodes, "instance", instanceId, async sentinel =>
        {
            await nodes.B.WorkflowDispatcher.DispatchAsync(new DispatchWorkflowInstanceRequest(sentinel), null);
        });
    }

    [Fact]
    public async Task StimulusDispatcher_resumes_a_bookmark_once_when_no_node_fails()
    {
        await using var nodes = await StartNodesAsync();

        var bookmarkId = Guid.NewGuid().ToString("N");
        await nodes.A.StimulusDispatcher.SendAsync(new DispatchStimulusRequest { StimulusHash = bookmarkId });
        await WaitOnceWhenNoFailureAsync(nodes, "stimulus", bookmarkId, async sentinel =>
        {
            await nodes.A.StimulusDispatcher.SendAsync(new DispatchStimulusRequest { StimulusHash = sentinel });
        });
    }

    [Fact]
    public async Task WorkflowCancellationDispatcher_cancels_instance_running_on_the_other_node()
    {
        await using var nodes = await StartNodesAsync();

        var instanceId = "hold:" + Guid.NewGuid().ToString("N");
        await nodes.A.WorkflowDispatcher.DispatchAsync(new DispatchWorkflowInstanceRequest(instanceId), null);
        await nodes.Probe.WaitHoldEnteredAsync();
        var ownerId = nodes.Probe.LastHoldNodeId!;
        var other = nodes.Other(ownerId);

        await other.CancellationDispatcher.DispatchAsync(new DispatchCancelWorkflowRequest { WorkflowInstanceId = instanceId });
        await nodes.Probe.WaitCancelledAsync(instanceId);

        Assert.True(nodes.Probe.IsCancelled(instanceId));
        Assert.NotEqual(ownerId, other.NodeId);
    }

    [Fact]
    public async Task AlterationJobDispatcher_runs_each_job_once_when_no_node_fails()
    {
        await using var nodes = await StartNodesAsync();

        var jobId = Guid.NewGuid().ToString("N");
        await nodes.A.AlterationJobDispatcher.DispatchAsync(jobId);
        await WaitOnceWhenNoFailureAsync(nodes, "alteration", jobId, sentinel =>
            nodes.B.AlterationJobDispatcher.DispatchAsync(sentinel).AsTask());
    }

    [Fact]
    public async Task ChangeTokenSignal_invalidates_both_nodes_and_restart_does_not_replay()
    {
        await using var nodes = await StartNodesAsync();

        var key = Guid.NewGuid().ToString("N");
        var firedA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firedB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (nodes.A.ChangeTokenInvoker.GetToken(key).RegisterChangeCallback(_ => firedA.TrySetResult(), null))
        using (nodes.B.ChangeTokenInvoker.GetToken(key).RegisterChangeCallback(_ => firedB.TrySetResult(), null))
        {
            await nodes.A.ChangeTokenPublisher.PublishAsync(key);
            await DispatchTimeouts.WaitAsync(firedA, because: "Node A did not invalidate.");
            await DispatchTimeouts.WaitAsync(firedB, because: "Node B did not invalidate.");
        }

        var restarted = await nodes.ReplaceAsync(nodes.B, "b-restarted");
        var replayed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var freshKey = Guid.NewGuid().ToString("N");
        var freshFired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (restarted.ChangeTokenInvoker.GetToken(key).RegisterChangeCallback(_ => replayed.TrySetResult(), null))
        using (restarted.ChangeTokenInvoker.GetToken(freshKey).RegisterChangeCallback(_ => freshFired.TrySetResult(), null))
        {
            await nodes.A.ChangeTokenPublisher.PublishAsync(freshKey);
            await DispatchTimeouts.WaitAsync(freshFired, because: "Restarted node did not receive a new signal.");
            Assert.False(replayed.Task.IsCompleted, "Restarted node replayed an old change-token signal.");
        }
    }

    [Fact]
    public async Task Publishing_a_definition_on_A_refreshes_B_registry()
    {
        await using var nodes = await StartNodesAsync();

        var versionId = Guid.NewGuid().ToString("N");
        await PublishDefinitionPublishedAsync(nodes.A, versionId);
        await nodes.Probe.WaitRegistryAsync(nodes.B.NodeId, versionId);
        Assert.Contains(versionId, nodes.Probe.Registry(nodes.B.NodeId));
    }

    [Fact]
    public async Task Tenant_round_trips_as_a_header_and_unknown_tenant_is_not_retried()
    {
        await using var nodes = await StartNodesAsync();

        var underX = Guid.NewGuid().ToString("N");
        using (nodes.A.TenantAccessor.PushContext(new Tenant { Id = SpikeTenantsProvider.TenantX, Name = "Tenant X" }))
            await nodes.A.WorkflowDispatcher.DispatchAsync(new DispatchWorkflowDefinitionRequest("def") { InstanceId = underX }, null);
        await nodes.Probe.WaitCompletedAsync("definition", underX);
        Assert.Equal(SpikeTenantsProvider.TenantX, nodes.Probe.LastCompletion("definition", underX).TenantId);

        var noHeader = Guid.NewGuid().ToString("N");
        await nodes.A.WorkflowDispatcher.DispatchAsync(new DispatchWorkflowDefinitionRequest("def") { InstanceId = noHeader }, null);
        await nodes.Probe.WaitCompletedAsync("definition", noHeader);
        Assert.Equal(Tenant.DefaultTenantId, nodes.Probe.LastCompletion("definition", noHeader).TenantId);

        var unknown = Guid.NewGuid().ToString("N");
        using (nodes.A.TenantAccessor.PushContext(new Tenant { Id = "no-such-tenant", Name = "missing" }))
            await nodes.A.WorkflowDispatcher.DispatchAsync(new DispatchWorkflowDefinitionRequest("def") { InstanceId = unknown }, null);
        await nodes.Probe.WaitErrorQueueAsync();
        Assert.Equal(0, nodes.Probe.CompletionCount("definition", unknown));
        Assert.True(nodes.Probe.AttemptCount("definition", unknown) <= 1);
    }

    [Fact]
    public async Task Throwing_handler_is_retried_then_error_queued()
    {
        await using var nodes = await StartNodesAsync();

        var throwing = "throw:" + Guid.NewGuid().ToString("N");
        await nodes.A.AlterationJobDispatcher.DispatchAsync(throwing);
        await nodes.Probe.WaitErrorQueueAsync();
        Assert.Equal(nodes.RetryCount + 1, nodes.Probe.AttemptCount("alteration", throwing));
        Assert.Equal(0, nodes.Probe.CompletionCount("alteration", throwing));
    }

    [Fact]
    public async Task Stopped_node_redelivers_and_work_completes()
    {
        await using var nodes = await StartNodesAsync();

        var held = "hold:" + Guid.NewGuid().ToString("N");
        await nodes.A.AlterationJobDispatcher.DispatchAsync(held);
        await nodes.Probe.WaitHoldEnteredAsync();
        var ownerId = nodes.Probe.LastHoldNodeId!;
        var owner = ownerId == nodes.A.NodeId ? nodes.A : nodes.B;
        await owner.DisposeAsync();
        await nodes.Probe.WaitCompletedAsync("alteration", held);
        Assert.True(nodes.Probe.AttemptCount("alteration", held) >= 2, "Message was not redelivered after the owner stopped mid-handler.");
        Assert.True(nodes.Probe.CompletionCount("alteration", held) >= 1, "Redelivered work did not complete.");
    }

    private static async Task WaitOnceWhenNoFailureAsync(
        DistributedDispatchHarness nodes,
        string kind,
        string workId,
        Func<string, Task> dispatchSentinel)
    {
        await nodes.Probe.WaitCompletedAsync(kind, workId);
        var sentinel = "sentinel-" + Guid.NewGuid().ToString("N");
        await dispatchSentinel(sentinel);
        await nodes.Probe.WaitCompletedAsync(kind, sentinel);
        Assert.Equal(1, nodes.Probe.CompletionCount(kind, workId));
    }
}
