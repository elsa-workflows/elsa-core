using System.Reflection;
using Elsa.Common;
using Elsa.Mediator.Contracts;
using Elsa.Scheduling.Options;
using Elsa.Scheduling.ScheduledTasks;
using Elsa.Scheduling.Services;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OptionsFactory = Microsoft.Extensions.Options.Options;

namespace Elsa.Scheduling.UnitTests.ScheduledTasks;

/// <summary>
/// Timers scheduled during a workflow burst must not capture <see cref="WorkflowExecutionScope"/> via <see cref="ExecutionContext"/>.
/// </summary>
public class ScheduledTaskExecutionContextFlowTests : IDisposable
{
    private static readonly DateTimeOffset DefaultNow = new(2025, 11, 06, 22, 50, 00, 0, TimeSpan.Zero);

    private readonly ServiceProvider _serviceProvider;
    private readonly ICommandSender _commandSender;
    private readonly ISystemClock _systemClock;
    private readonly ICronParser _cronParser;
    private readonly ILogger<ScheduledSpecificInstantTask> _specificInstantLogger;
    private readonly ILogger<ScheduledRecurringTask> _recurringLogger;
    private readonly ILogger<ScheduledCronTask> _cronLogger;
    private readonly PastDueScheduleStaggerer _pastDueScheduleStaggerer = new(OptionsFactory.Create(new SchedulingOptions
    {
        MinimumPastDueScheduleDelay = TimeSpan.FromMilliseconds(10),
        PastDueScheduleStaggerInterval = TimeSpan.FromMilliseconds(25),
        PastDueScheduleStaggerWindow = TimeSpan.FromMilliseconds(100)
    }));
    private readonly List<IDisposable> _tasksToDispose = [];

    public ScheduledTaskExecutionContextFlowTests()
    {
        var services = new ServiceCollection();
        _systemClock = Substitute.For<ISystemClock>();
        _cronParser = Substitute.For<ICronParser>();
        _specificInstantLogger = Substitute.For<ILogger<ScheduledSpecificInstantTask>>();
        _recurringLogger = Substitute.For<ILogger<ScheduledRecurringTask>>();
        _cronLogger = Substitute.For<ILogger<ScheduledCronTask>>();
        _commandSender = Substitute.For<ICommandSender>();
        services.AddSingleton(_commandSender);
        _serviceProvider = services.BuildServiceProvider();
    }

    [Fact]
    public async Task SpecificInstantTimer_ScheduledFromActiveScope_HasNullWorkflowExecutionScopeCurrent()
    {
        await AssertTimerCallbackHasNoAmbientScope(() =>
        {
            _systemClock.UtcNow.Returns(DefaultNow);
            var scheduledTask = new ScheduledSpecificInstantTask(
                Substitute.For<ITask>(),
                DefaultNow,
                _systemClock,
                _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
                _specificInstantLogger,
                _pastDueScheduleStaggerer);
            _tasksToDispose.Add(scheduledTask);
        });
    }

    [Fact]
    public async Task RecurringTimer_ScheduledFromActiveScope_HasNullWorkflowExecutionScopeCurrent()
    {
        await AssertTimerCallbackHasNoAmbientScope(() =>
        {
            _systemClock.UtcNow.Returns(DefaultNow);
            var scheduledTask = new ScheduledRecurringTask(
                Substitute.For<ITask>(),
                DefaultNow,
                TimeSpan.FromMinutes(5),
                _systemClock,
                _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
                _recurringLogger);
            _tasksToDispose.Add(scheduledTask);
        });
    }

    [Fact]
    public async Task CronTimer_ScheduledFromActiveScope_HasNullWorkflowExecutionScopeCurrent()
    {
        await AssertTimerCallbackHasNoAmbientScope(() =>
        {
            _systemClock.UtcNow.Returns(DefaultNow);
            _cronParser.GetNextOccurrence(Arg.Any<string>()).Returns(DefaultNow);
            var scheduledTask = new ScheduledCronTask(
                Substitute.For<ITask>(),
                "0 */5 * * * *",
                _cronParser,
                _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
                _systemClock,
                _cronLogger);
            _tasksToDispose.Add(scheduledTask);
        });
    }

    private async Task AssertTimerCallbackHasNoAmbientScope(Action scheduleTask)
    {
        // Arrange
        WorkflowExecutionScope? scopeWhenTimerFired = null;
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _commandSender
            .SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                scopeWhenTimerFired = GetAmbientWorkflowExecutionScope();
                fired.TrySetResult();
                return Task.CompletedTask;
            });

        // Act
        using (WorkflowExecutionScope.Begin("9355-timer-context-flow"))
        {
            Assert.NotNull(GetAmbientWorkflowExecutionScope());
            scheduleTask();
            await fired.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // Assert
        Assert.Null(scopeWhenTimerFired);
    }

    /// <summary>
    /// <see cref="WorkflowExecutionScope"/> keeps its ambient current private; tests read it directly
    /// to assert that timer callbacks do not inherit the scheduling burst's scope.
    /// </summary>
    private static WorkflowExecutionScope? GetAmbientWorkflowExecutionScope()
    {
        var field = typeof(WorkflowExecutionScope).GetField("Current", BindingFlags.NonPublic | BindingFlags.Static);
        if (field is null)
            throw new InvalidOperationException("WorkflowExecutionScope.Current was not found.");

        var asyncLocal = (AsyncLocal<WorkflowExecutionScope?>)field.GetValue(null)!;
        return asyncLocal.Value;
    }

    public void Dispose()
    {
        foreach (var task in _tasksToDispose)
            task.Dispose();

        Thread.Sleep(10);
        _serviceProvider.Dispose();
    }
}
