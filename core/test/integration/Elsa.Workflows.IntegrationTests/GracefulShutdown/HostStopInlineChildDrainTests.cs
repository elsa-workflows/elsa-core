using Elsa.Common;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Mediator.HostedServices;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Activities;
using Elsa.Workflows.Runtime.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.GracefulShutdown;

/// <summary>
/// A host-stop drain of a parent waiting on an inline child must not store either row as Cancelled;
/// both stay resumable from their last committed state.
/// </summary>
public class HostStopInlineChildDrainTests(ITestOutputHelper testOutputHelper) : IAsyncDisposable
{
    private readonly InlineChildDrainGate _gate = new();
    private BackgroundCommandSenderHostedService? _commandSender;

    [Fact(DisplayName = "A host-stop drain of a parent waiting on an inline child stores neither as Cancelled and both remain resumable")]
    public async Task HostStopDrainOfParentWaitingOnInlineChild_DoesNotStoreCancelled()
    {
        var services = new TestApplicationBuilder(testOutputHelper)
            .AddActivitiesFrom<InlineChildDrainWait>()
            .AddWorkflow<InlineChildDrainChildWorkflow>()
            .AddWorkflow<InlineChildDrainParentWorkflow>()
            .ConfigureServices(s => s.AddSingleton(_gate))
            .ConfigureElsa(elsa => elsa.UseWorkflowRuntime(runtime => runtime.ConfigureGracefulShutdown(options =>
            {
                options.DrainDeadline = TimeSpan.FromMilliseconds(50);
                options.IngressPauseTimeout = TimeSpan.FromMilliseconds(50);
                options.InterruptOnHostStop = true;
            })))
            .Build();
        await services.PopulateRegistriesAsync();

        var runtime = services.GetRequiredService<IWorkflowRuntime>();
        var registry = services.GetRequiredService<IExecutionCycleRegistry>();
        var client = await runtime.CreateClientAsync();
        var run = client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(InlineChildDrainParentWorkflow), VersionOptions.Published)
        });
        await _gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var parentId = client.WorkflowInstanceId;

        var parentCycles = registry.ListActiveCycles().Where(cycle => cycle.WorkflowInstanceId == parentId).ToList();
        Assert.NotEmpty(parentCycles);
        var childCycles = registry.ListActiveCycles().Where(cycle => cycle.WorkflowInstanceId != parentId).ToList();
        Assert.NotEmpty(childCycles);

        var outcome = await services.GetRequiredService<IDrainOrchestrator>().DrainAsync(DrainTrigger.HostStopSignal);
        Assert.Equal(DrainResult.DeadlineExceeded, outcome.OverallResult);

        _gate.Continue.TrySetResult();
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (!ex.IsFatal() && ex is not TimeoutException)
        {
            // The cut-off runner may surface cancellation after interrupt.
        }

        var parent = await FindAsync(services, parentId);
        Assert.NotNull(parent);
        Assert.NotEqual((WorkflowStatus.Finished, WorkflowSubStatus.Cancelled), (parent.Status, parent.SubStatus));
        Assert.Equal((WorkflowStatus.Running, WorkflowSubStatus.Interrupted), (parent.Status, parent.SubStatus));

        var child = await FindChildAsync(services, parentId);
        Assert.NotNull(child);
        Assert.NotEqual((WorkflowStatus.Finished, WorkflowSubStatus.Cancelled), (child.Status, child.SubStatus));
        Assert.Equal((WorkflowStatus.Running, WorkflowSubStatus.Interrupted), (child.Status, child.SubStatus));

        var requeued = await ScanAsync(services);
        Assert.Equal(2, requeued);
    }

    public async ValueTask DisposeAsync()
    {
        if (_commandSender is not null)
        {
            await _commandSender.StopAsync(CancellationToken.None);
        }
    }

    private static async Task<WorkflowInstance?> FindAsync(IServiceProvider services, string instanceId)
    {
        using var scope = services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>().FindAsync(new WorkflowInstanceFilter { Id = instanceId });
    }

    private static async Task<WorkflowInstance?> FindChildAsync(IServiceProvider services, string parentId)
    {
        using var scope = services.CreateScope();
        var children = await scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>().FindManyAsync(new WorkflowInstanceFilter
        {
            DefinitionId = nameof(InlineChildDrainChildWorkflow),
            ParentWorkflowInstanceIds = [parentId]
        });
        return children.FirstOrDefault();
    }

    private async Task<int> ScanAsync(IServiceProvider services)
    {
        _commandSender = services.GetServices<IHostedService>().OfType<BackgroundCommandSenderHostedService>().Single();
        await _commandSender.StartAsync(CancellationToken.None);
        using var scope = services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IInterruptedRecoveryScanner>().ScanAndRequeueAsync(CancellationToken.None);
    }
}

public sealed class InlineChildDrainGate
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public class InlineChildDrainWait : CodeActivity
{
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        var gate = context.GetRequiredService<InlineChildDrainGate>();
        gate.Started.TrySetResult();
        await gate.Continue.Task;
    }
}

public class InlineChildDrainChildWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder) => builder.Root = new InlineChildDrainWait();
}

public class InlineChildDrainParentWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder)
    {
        builder.Root = new ExecuteWorkflow
        {
            WorkflowDefinitionId = new(nameof(InlineChildDrainChildWorkflow)),
            WaitForCompletion = new(true)
        };
    }
}
