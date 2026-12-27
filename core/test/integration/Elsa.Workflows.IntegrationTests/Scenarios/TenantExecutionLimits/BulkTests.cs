using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Mediator.HostedServices;
using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Activities;
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.TenantExecutionLimits;

/// <summary>
/// A bulk dispatch rejected part-way by the tenant queue limit (issue #9219): the children that
/// were accepted still finish, and their completions still reach the parent instead of being
/// purged unmatched while the parent waits forever.
/// </summary>
public class BulkTests(ITestOutputHelper testOutputHelper) : IAsyncLifetime
{
    private readonly IServiceProvider _services = new TestApplicationBuilder(testOutputHelper)
        .AddWorkflow<BulkChildWorkflow>()
        .AddWorkflow<BulkParentWorkflow>()
        .ConfigureServices(services => services.Configure<TenantExecutionLimitOptions>(options =>
            options.Default.MaxQueueDepth = 2))
        .Build();

    public async Task InitializeAsync() => await _services.PopulateRegistriesAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "Bulk dispatch rejected by the tenant queue limit still receives the accepted children's completions")]
    public async Task BulkDispatch_QueueLimitRejectsThirdChild_AcceptedChildrenStillCompleteTheParent()
    {
        // The background command sender is not running yet, so the first two dispatched children
        // hold both queue slots and the third dispatch is rejected by the tenant queue limit.
        var starter = _services.GetRequiredService<IWorkflowStarter>();
        var response = await starter.StartWorkflowAsync(new StartWorkflowRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(BulkParentWorkflow), VersionOptions.Published)
        });
        Assert.False(response.CannotStart);
        var parentId = Assert.IsType<string>(response.WorkflowInstanceId);

        // The waiting bookmark exists from before the dispatch loop, so completions have somewhere to land.
        var faulted = await ExportStateAsync(parentId);
        Assert.NotEmpty(faulted.Bookmarks);

        // Let the accepted children run and finish, then deliver their completion resumes.
        var commandProcessor = _services.GetServices<IHostedService>().OfType<BackgroundCommandSenderHostedService>().Single();
        await commandProcessor.StartAsync(CancellationToken.None);
        try
        {
            var children = await WaitForChildrenAsync(parentId, 2);
            Assert.All(children, child => Assert.Equal(WorkflowStatus.Finished, child.Status));

            var bookmarkQueue = _services.GetRequiredService<IBookmarkQueueProcessor>();
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await bookmarkQueue.ProcessAsync();
                var parent = await ExportStateAsync(parentId);
                if (parent.Status == WorkflowStatus.Finished)
                    return;
                await Task.Delay(50);
            }

            var last = await ExportStateAsync(parentId);
            Assert.Fail($"Parent did not finish after the accepted children completed: {last.Status}/{last.SubStatus}, bookmarks {last.Bookmarks.Count}.");
        }
        finally
        {
            await commandProcessor.StopAsync(CancellationToken.None);
        }
    }

    private async Task<IReadOnlyList<WorkflowState>> WaitForChildrenAsync(string parentId, int expectedCount)
    {
        var store = _services.GetRequiredService<IWorkflowInstanceStore>();
        var filter = new WorkflowInstanceFilter
        {
            DefinitionId = nameof(BulkChildWorkflow),
            ParentWorkflowInstanceIds = [parentId]
        };

        for (var attempt = 0; attempt < 200; attempt++)
        {
            var children = (await store.FindManyAsync(filter)).Select(x => x.WorkflowState).ToList();
            if (children.Count == expectedCount && children.All(child => child.Status == WorkflowStatus.Finished))
                return children;
            await Task.Delay(50);
        }

        var last = (await store.FindManyAsync(filter)).Select(x => x.WorkflowState).ToList();
        Assert.Fail($"Expected {expectedCount} finished children, found {last.Count}: [{string.Join(", ", last.Select(x => $"{x.Status}/{x.SubStatus}"))}].");
        throw new InvalidOperationException();
    }

    private async Task<WorkflowState> ExportStateAsync(string instanceId)
    {
        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var client = await runtime.CreateClientAsync(instanceId);
        return await client.ExportStateAsync();
    }
}

public class BulkParentWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new BulkDispatchWorkflows
        {
            WorkflowDefinitionId = new(nameof(BulkChildWorkflow)),
            Items = new(new[] { "one", "two", "three" }),
            WaitForCompletion = new(true)
        };
    }
}

public class BulkChildWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new WriteLine("Bulk child executed");
    }
}
