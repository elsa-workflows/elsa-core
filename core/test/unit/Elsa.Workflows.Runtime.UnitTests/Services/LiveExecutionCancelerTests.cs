using System.Collections.Concurrent;
using Elsa.Common;
using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.Runtime.Services;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Elsa.Workflows.Runtime.UnitTests.Services;

public class LiveExecutionCancelerTests
{
    [Fact(DisplayName = "A caller-token cancel during persist after unwind still saves Cancelled on the retained handle")]
    public async Task CancelAsync_CallerTokenCancelledDuringPersistAfterUnwind_PersistsCancelled()
    {
        // Arrange
        var instanceId = "instance-1";
        var enteredPersist = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continuePersist = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activityContext = await new ActivityTestFixture(new WriteLine("test")).BuildAsync();
        var graph = activityContext.WorkflowExecutionContext.WorkflowGraph;
        var state = new WorkflowState
        {
            Id = instanceId,
            DefinitionVersionId = "def-v1",
            Status = WorkflowStatus.Running,
            SubStatus = WorkflowSubStatus.Executing
        };
        var instance = new WorkflowInstance
        {
            Id = instanceId,
            Status = WorkflowStatus.Running,
            SubStatus = WorkflowSubStatus.Executing,
            DefinitionVersionId = "def-v1",
            WorkflowState = state
        };

        var instanceManager = Substitute.For<IWorkflowInstanceManager>();
        instanceManager.FindByIdAsync(instanceId, Arg.Any<CancellationToken>()).Returns(_ => WaitForPersistGateAsync());
        async Task<WorkflowInstance?> WaitForPersistGateAsync()
        {
            enteredPersist.TrySetResult();
            await continuePersist.Task;
            return instance;
        }
        instanceManager.ExistsAsync(instanceId, Arg.Any<CancellationToken>()).Returns(true);
        instanceManager.SaveAsync(Arg.Any<WorkflowState>(), Arg.Any<CancellationToken>()).Returns(instance);

        var definitionService = Substitute.For<IWorkflowDefinitionService>();
        definitionService.TryFindWorkflowGraphAsync(Arg.Any<WorkflowDefinitionHandle>(), Arg.Any<CancellationToken>())
            .Returns(new WorkflowGraphFindResult(new WorkflowDefinition { Id = "def-v1" }, graph));

        var canceler = Substitute.For<IWorkflowCanceler>();
        canceler.CancelWorkflowAsync(Arg.Any<WorkflowGraph>(), Arg.Any<WorkflowState>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var workflowState = call.Arg<WorkflowState>();
                workflowState.Status = WorkflowStatus.Finished;
                workflowState.SubStatus = WorkflowSubStatus.Cancelled;
                return Task.FromResult(workflowState);
            });

        var services = new ServiceCollection();
        services.AddSingleton(instanceManager);
        services.AddSingleton(definitionService);
        services.AddSingleton(canceler);
        var serviceProvider = services.BuildServiceProvider();

        var sources = Substitute.For<IIngressSourceRegistry>();
        sources.Snapshot().Returns(Array.Empty<IngressSourceSnapshot>());
        var clock = Substitute.For<ISystemClock>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        var registry = new ExecutionCycleRegistry(sources, clock);
        var handle = registry.BeginCycle(instanceId, ingressSourceName: null, CancellationToken.None);

        var sut = new LiveExecutionCanceler(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            registry,
            NullLogger<LiveExecutionCanceler>.Instance);

        using var cts = new CancellationTokenSource();

        // Act
        var cancel = sut.CancelAsync(instanceId, cts.Token);
        await WaitUntilAsync(() => handle.IsCancelled, TimeSpan.FromSeconds(5));
        handle.Dispose();
        await enteredPersist.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();
        continuePersist.TrySetResult();

        try
        {
            await cancel.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
        }

        // Assert
        await instanceManager.Received().SaveAsync(
            Arg.Is<WorkflowState>(saved => saved.Status == WorkflowStatus.Finished && saved.SubStatus == WorkflowSubStatus.Cancelled),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "A deferred persist skips a missing instance row")]
    public async Task PersistCancelledAsync_MissingRow_DoesNotSave()
    {
        // Arrange
        var instanceManager = Substitute.For<IWorkflowInstanceManager>();
        instanceManager.FindByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((WorkflowInstance?)null);
        var services = new ServiceCollection();
        services.AddSingleton(instanceManager);
        services.AddSingleton(Substitute.For<IWorkflowDefinitionService>());
        services.AddSingleton(Substitute.For<IWorkflowCanceler>());
        var serviceProvider = services.BuildServiceProvider();
        var sources = Substitute.For<IIngressSourceRegistry>();
        sources.Snapshot().Returns(Array.Empty<IngressSourceSnapshot>());
        var clock = Substitute.For<ISystemClock>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        var sut = new LiveExecutionCanceler(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new ExecutionCycleRegistry(sources, clock),
            NullLogger<LiveExecutionCanceler>.Instance);

        // Act
        await sut.PersistCancelledAsync("missing");

        // Assert
        await instanceManager.DidNotReceive().SaveAsync(Arg.Any<WorkflowState>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "A deferred persist skips Save when delete has tombstoned the instance")]
    public async Task MarkDeletedAsync_WhileDeferredPersistPending_DoesNotSave()
    {
        // Arrange
        var instanceId = "instance-pending";
        var fixture = await CreatePersistFixtureAsync(instanceId, TimeSpan.FromMilliseconds(50));
        var handle = fixture.Registry.BeginCycle(instanceId, ingressSourceName: null, CancellationToken.None);

        // Act
        var outcome = await fixture.Sut.CancelAsync(instanceId, CancellationToken.None);
        Assert.Equal(LiveExecutionCanceler.Outcome.Pending, outcome);
        await fixture.Sut.MarkDeletedAsync(instanceId, CancellationToken.None);
        handle.Dispose();
        await WaitUntilAsync(() => fixture.FindCalled.Task.IsCompleted, TimeSpan.FromSeconds(5));

        // Assert
        await fixture.InstanceManager.DidNotReceive().SaveAsync(Arg.Any<WorkflowState>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Delete racing a deferred save already in progress leaves the row deleted")]
    public async Task MarkDeletedAsync_WhileDeferredSaveInProgress_RowStaysDeleted()
    {
        // Arrange
        var instanceId = "instance-saving";
        var fixture = await CreatePersistFixtureAsync(instanceId, TimeSpan.FromMilliseconds(50));
        var rows = new ConcurrentDictionary<string, WorkflowInstance>();
        rows[instanceId] = fixture.Instance;
        var enteredSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saveFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.InstanceManager.SaveAsync(Arg.Any<WorkflowState>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            enteredSave.TrySetResult();
            await continueSave.Task;
            await Task.Delay(50);
            rows[instanceId] = fixture.Instance;
            saveFinished.TrySetResult();
            return fixture.Instance;
        });
        var handle = fixture.Registry.BeginCycle(instanceId, ingressSourceName: null, CancellationToken.None);

        // Act
        var outcome = await fixture.Sut.CancelAsync(instanceId, CancellationToken.None);
        Assert.Equal(LiveExecutionCanceler.Outcome.Pending, outcome);
        handle.Dispose();
        await enteredSave.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var markDeleted = fixture.Sut.MarkDeletedAsync(instanceId, CancellationToken.None);
        continueSave.TrySetResult();
        await markDeleted.WaitAsync(TimeSpan.FromSeconds(5));
        rows.TryRemove(instanceId, out _);
        await saveFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        Assert.False(rows.ContainsKey(instanceId));
    }

    private static async Task<PersistFixture> CreatePersistFixtureAsync(string instanceId, TimeSpan settleTimeout)
    {
        var activityContext = await new ActivityTestFixture(new WriteLine("test")).BuildAsync();
        var graph = activityContext.WorkflowExecutionContext.WorkflowGraph;
        var state = new WorkflowState
        {
            Id = instanceId,
            DefinitionVersionId = "def-v1",
            Status = WorkflowStatus.Running,
            SubStatus = WorkflowSubStatus.Executing
        };
        var instance = new WorkflowInstance
        {
            Id = instanceId,
            Status = WorkflowStatus.Running,
            SubStatus = WorkflowSubStatus.Executing,
            DefinitionVersionId = "def-v1",
            WorkflowState = state
        };

        var findCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var instanceManager = Substitute.For<IWorkflowInstanceManager>();
        instanceManager.FindByIdAsync(instanceId, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            findCalled.TrySetResult();
            return Task.FromResult<WorkflowInstance?>(instance);
        });
        instanceManager.ExistsAsync(instanceId, Arg.Any<CancellationToken>()).Returns(true);
        instanceManager.SaveAsync(Arg.Any<WorkflowState>(), Arg.Any<CancellationToken>()).Returns(instance);

        var definitionService = Substitute.For<IWorkflowDefinitionService>();
        definitionService.TryFindWorkflowGraphAsync(Arg.Any<WorkflowDefinitionHandle>(), Arg.Any<CancellationToken>())
            .Returns(new WorkflowGraphFindResult(new WorkflowDefinition { Id = "def-v1" }, graph));

        var canceler = Substitute.For<IWorkflowCanceler>();
        canceler.CancelWorkflowAsync(Arg.Any<WorkflowGraph>(), Arg.Any<WorkflowState>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var workflowState = call.Arg<WorkflowState>();
                workflowState.Status = WorkflowStatus.Finished;
                workflowState.SubStatus = WorkflowSubStatus.Cancelled;
                return Task.FromResult(workflowState);
            });

        var services = new ServiceCollection();
        services.AddSingleton(instanceManager);
        services.AddSingleton(definitionService);
        services.AddSingleton(canceler);
        var serviceProvider = services.BuildServiceProvider();
        var sources = Substitute.For<IIngressSourceRegistry>();
        sources.Snapshot().Returns(Array.Empty<IngressSourceSnapshot>());
        var clock = Substitute.For<ISystemClock>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        var registry = new ExecutionCycleRegistry(sources, clock);
        var options = Microsoft.Extensions.Options.Options.Create(new LiveExecutionCancelOptions
        {
            SettleTimeout = settleTimeout
        });
        var sut = new LiveExecutionCanceler(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            registry,
            NullLogger<LiveExecutionCanceler>.Instance,
            options: options);

        return new PersistFixture
        {
            Sut = sut,
            Registry = registry,
            InstanceManager = instanceManager,
            Instance = instance,
            FindCalled = findCalled
        };
    }

    private sealed class PersistFixture
    {
        public required LiveExecutionCanceler Sut { get; init; }
        public required ExecutionCycleRegistry Registry { get; init; }
        public required IWorkflowInstanceManager InstanceManager { get; init; }
        public required WorkflowInstance Instance { get; init; }
        public required TaskCompletionSource FindCalled { get; init; }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException($"Condition was not met within {timeout}.");
    }
}
