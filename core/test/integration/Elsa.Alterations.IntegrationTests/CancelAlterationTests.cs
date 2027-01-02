using Elsa.Alterations.AlterationTypes;
using Elsa.Alterations.Core.Contracts;
using Elsa.Alterations.Extensions;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Activities;
using Elsa.Workflows.Runtime.Messages;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Alterations.IntegrationTests;

public sealed class CancelAlterationTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly IServiceProvider _services = new TestApplicationBuilder(output)
        .ConfigureElsa(elsa => elsa.UseAlterations())
        .AddActivitiesFrom<CancelAlterationGatedActivity>()
        .AddWorkflow<CancelAlterationWorkflow>()
        .AddWorkflow<CancelAlterationGatedWorkflow>()
        .Build();

    public Task InitializeAsync() => _services.PopulateRegistriesAsync();
    public async Task DisposeAsync() => await ((IAsyncDisposable)_services).DisposeAsync();

    [Fact(DisplayName = "The Cancel alteration persists a suspended instance as Finished/Cancelled")]
    public async Task CancelAlterationPersistsFinishedCancelled()
    {
        // Arrange
        var client = await _services.GetRequiredService<IWorkflowRuntime>().CreateClientAsync();
        var suspended = await client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(CancelAlterationWorkflow), VersionOptions.Published)
        });
        Assert.Equal(WorkflowSubStatus.Suspended, suspended.SubStatus);

        // Act
        var results = await _services.GetRequiredService<IAlterationRunner>().RunAsync([client.WorkflowInstanceId], [new Cancel()]);

        // Assert
        Assert.True(Assert.Single(results).IsSuccessful);
        var state = await client.ExportStateAsync();
        Assert.Equal((WorkflowStatus.Finished, WorkflowSubStatus.Cancelled), (state.Status, state.SubStatus));
    }

    [Fact(DisplayName = "The Cancel alteration stops an in-flight instance and stores Finished/Cancelled")]
    public async Task CancelAlteration_InFlightInstance_StopsRunAndStoresCancelled()
    {
        // Arrange
        CancelAlterationGatedActivity.Reset();
        var runtime = _services.GetRequiredService<IWorkflowRuntime>();
        var registry = _services.GetRequiredService<IExecutionCycleRegistry>();
        var client = await runtime.CreateClientAsync();
        var run = client.CreateAndRunInstanceAsync(new()
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(CancelAlterationGatedWorkflow), VersionOptions.Published)
        });
        await CancelAlterationGatedActivity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Act
        var results = await _services.GetRequiredService<IAlterationRunner>().RunAsync([client.WorkflowInstanceId], [new Cancel()]);
        await CancelAlterationGatedActivity.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await AwaitRunAsync(run);

        // Assert
        Assert.True(Assert.Single(results).IsSuccessful);
        Assert.DoesNotContain(registry.ListActiveCycles(), cycle => cycle.WorkflowInstanceId == client.WorkflowInstanceId);
        var state = await client.ExportStateAsync();
        Assert.Equal((WorkflowStatus.Finished, WorkflowSubStatus.Cancelled), (state.Status, state.SubStatus));
    }

    private static async Task AwaitRunAsync(Task<RunWorkflowInstanceResponse> run)
    {
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (OperationCanceledException)
        {
            // A token-honouring live run surfaces cancellation after Cancel().
        }
    }

    public class CancelAlterationWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder) => builder.Root = new Event("cancel-alteration-go");
    }

    public class CancelAlterationGatedWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder) => builder.Root = new CancelAlterationGatedActivity();
    }

    public class CancelAlterationGatedActivity : CodeActivity
    {
        public static TaskCompletionSource Started { get; private set; } = CreateGate();
        public static TaskCompletionSource Cancelled { get; private set; } = CreateGate();

        public static void Reset()
        {
            Started = CreateGate();
            Cancelled = CreateGate();
        }

        protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
        {
            using var registration = context.CancellationToken.Register(() => Cancelled.TrySetResult());
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
        }

        private static TaskCompletionSource CreateGate() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
