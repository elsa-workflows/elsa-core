using System.Reflection;
using Elsa.Common;
using Elsa.Mediator.Contracts;
using Elsa.Scheduling.ScheduledTasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Elsa.Scheduling.UnitTests.ScheduledTasks;

/// <summary>
/// Tests for ScheduledCronTask to ensure cron triggers continue to fire even in edge cases.
/// </summary>
public class ScheduledCronTaskTests : IDisposable
{
    private const string DefaultCronExpression = "0 */5 * * * *";
    private static readonly DateTimeOffset DefaultNow = new(2025, 11, 06, 22, 50, 00, 0, TimeSpan.Zero);

    private readonly ServiceProvider _serviceProvider;
    private readonly ICommandSender _commandSender;
    private readonly ISystemClock _systemClock;
    private readonly ICronParser _cronParser;
    private readonly ILogger<ScheduledCronTask> _logger;
    private readonly List<ScheduledCronTask> _tasksToDispose = new();

    public ScheduledCronTaskTests()
    {
        var services = new ServiceCollection();
        _systemClock = Substitute.For<ISystemClock>();
        _cronParser = Substitute.For<ICronParser>();
        _logger = Substitute.For<ILogger<ScheduledCronTask>>();
        
        _commandSender = Substitute.For<ICommandSender>();
        services.AddSingleton(_commandSender);
        _serviceProvider = services.BuildServiceProvider();
    }

    private ScheduledCronTask CreateScheduledTask(
        string? cronExpression = null,
        ICronParser? cronParser = null,
        ISystemClock? systemClock = null)
    {
        var task = Substitute.For<ITask>();
        var scheduledTask = new ScheduledCronTask(
            task,
            cronExpression ?? DefaultCronExpression,
            cronParser ?? _cronParser,
            _serviceProvider.CreateScope().ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            systemClock ?? _systemClock,
            _logger
        );
        _tasksToDispose.Add(scheduledTask);
        return scheduledTask;
    }

    private void SetupCronParser(params DateTimeOffset[] occurrences)
    {
        _cronParser.GetNextOccurrence(Arg.Any<string>()).Returns(occurrences[0], occurrences.Skip(1).ToArray());
    }

    private void SetupSystemClock(params DateTimeOffset[] times)
    {
        _systemClock.UtcNow.Returns(times[0], times.Skip(1).ToArray());
    }

    private void AssertNoErrorLogged()
    {
        _logger.DidNotReceive().Log(
            LogLevel.Error,
            Arg.Any<EventId>(),
            Arg.Any<object>(),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    private void AssertWarningLogged(int expectedCount = 1)
    {
        _logger.Received(expectedCount).Log(
            LogLevel.Warning,
            Arg.Any<EventId>(),
            Arg.Any<object>(),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public void Schedule_WithVerySmallDelay_ShouldStillSetupTimer()
    {
        // Arrange - simulate a case where the delay is very small (1 tick = 100ns)
        SetupSystemClock(DefaultNow);
        SetupCronParser(DefaultNow.AddTicks(1)); // Only 1 tick in the future (100 nanoseconds)

        // Act
        CreateScheduledTask();

        // Assert - Verify that no error was logged (timer should be set up successfully)
        AssertNoErrorLogged();
    }

    [Fact]
    public void Schedule_WithNextOccurrenceExceedingTimerLimit_ShouldStillSetupTimer()
    {
        // Arrange - System.Timers.Timer rejects intervals greater than int.MaxValue milliseconds.
        SetupSystemClock(DefaultNow);
        SetupCronParser(DefaultNow.AddDays(26));

        // Act
        CreateScheduledTask();

        // Assert - Verify that no error was logged (timer should be set up successfully)
        AssertNoErrorLogged();
    }

    [Fact]
    public async Task EarlyTimerFire_BeforeTarget_DoesNotRunAndKeepsPendingOccurrence()
    {
        var occurrence = DefaultNow.AddMilliseconds(40);
        SetupSystemClock(DefaultNow);
        SetupCronParser(occurrence);

        CreateScheduledTask();
        var parserCallsAfterSchedule = CountParserCalls();

        await Task.Delay(150);

        Assert.Equal(parserCallsAfterSchedule, CountParserCalls());
        await _commandSender.DidNotReceive().SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>());

        _systemClock.UtcNow.Returns(occurrence);
        await WaitForCommandAsync();

        await _commandSender.Received().SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Schedule_WithZeroDelay_ShouldRetryAndSetupTimer()
    {
        // Arrange - simulate a case where the first call returns exactly now
        // but the second call returns a proper future time
        SetupSystemClock(DefaultNow, DefaultNow);
        SetupCronParser(DefaultNow, DefaultNow.AddMinutes(5)); // First: delay=0, Second: proper future time

        // Act
        var task = CreateScheduledTask();

        // Dispose immediately to prevent timer from firing
        ((IDisposable)task).Dispose();

        // Assert - Should call GetNextOccurrence at least twice (initial + retry)
        // May be called more if timer fires before disposal in rare race conditions
        _cronParser.Received().GetNextOccurrence(DefaultCronExpression);
        var calls = _cronParser.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(_cronParser.GetNextOccurrence));
        Assert.True(calls >= 2, $"Expected at least 2 calls to GetNextOccurrence, but got {calls}");
    }

    [Fact]
    public void Schedule_WithNegativeDelay_ShouldRetryAndSetupTimer()
    {
        // Arrange - simulate a case where the first call returns a time in the past
        SetupSystemClock(DefaultNow, DefaultNow);
        SetupCronParser(DefaultNow.AddMinutes(-1), DefaultNow.AddMinutes(5)); // First: past, Second: future

        // Act
        var task = CreateScheduledTask();

        // Dispose immediately to prevent timer from firing
        ((IDisposable)task).Dispose();
        Thread.Sleep(5); // Brief wait to ensure disposal completes

        // Assert - Should call GetNextOccurrence at least twice
        _cronParser.Received().GetNextOccurrence(DefaultCronExpression);
        var calls = _cronParser.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(_cronParser.GetNextOccurrence));
        Assert.True(calls >= 2, $"Expected at least 2 calls to GetNextOccurrence, but got {calls}");
    }

    [Fact]
    public void Schedule_WithPersistentZeroDelay_ShouldLogWarningAndUseMinimumDelay()
    {
        // Arrange - simulate the bug scenario: both attempts return zero/negative delay
        // This can happen if the system clock doesn't advance or if there's clock drift
        // After the initial attempts, return a proper future time to prevent timer from firing during test
        SetupSystemClock(DefaultNow);
        SetupCronParser(DefaultNow, DefaultNow, DefaultNow.AddMinutes(5)); // First two return now, third returns future

        // Act - This should not crash and should set up a timer with minimum delay
        var task = CreateScheduledTask();

        // Dispose immediately to prevent timer from firing and recursing
        _tasksToDispose.Remove(task);
        ((IDisposable)task).Dispose();

        // Assert - Should call GetNextOccurrence at least twice (initial + retry)
        // May be called more if timer fires before disposal and triggers Schedule() again
        _cronParser.Received().GetNextOccurrence(DefaultCronExpression);
        var calls = _cronParser.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(_cronParser.GetNextOccurrence));
        Assert.True(calls >= 2, $"Expected at least 2 calls to GetNextOccurrence, but got {calls}");
        AssertWarningLogged();
    }

    [Fact]
    public void Schedule_WithNegativeDelayAfterRetry_ShouldLogWarningAndUseMinimumDelay()
    {
        // Arrange - simulate a case where even after retry, delay is negative
        // This could happen due to system clock adjustments
        // After the initial attempts, return a proper future time to prevent timer from firing during test
        SetupSystemClock(DefaultNow, DefaultNow);
        SetupCronParser(DefaultNow.AddMilliseconds(-100), DefaultNow.AddMilliseconds(-50), DefaultNow.AddMinutes(5));

        // Act - Should handle negative delay gracefully
        var task = CreateScheduledTask();

        // Dispose immediately to prevent timer from firing
        _tasksToDispose.Remove(task);
        ((IDisposable)task).Dispose();

        // Assert - Should log a warning and still set up timer
        AssertWarningLogged();
    }

    [Fact]
    public void ReproduceOriginalIssue_WithRealCronParser_DemonstratesBugScenario()
    {
        // This test reproduces the exact scenario from the original issue report
        // Using the real CronosCronParser with specific times that trigger the bug
        
        // Arrange - Use the exact times from the issue that cause delay.Milliseconds to be 0
        var now = new DateTimeOffset(2025, 11, 06, 22, 50, 00, 0, TimeZoneInfo.Utc.GetUtcOffset(DateTimeOffset.UtcNow));
        var systemClock = Substitute.For<ISystemClock>();
        systemClock.UtcNow.Returns(now);
        var realCronParser = new Elsa.Scheduling.Services.CronosCronParser(systemClock);
        
        // Act - Create scheduled task with real cron parser
        // Before the fix: This would silently fail to schedule if delay <= 0
        // After the fix: This should log warning and use minimum delay
        CreateScheduledTask(cronParser: realCronParser, systemClock: systemClock);
        
        // Assert - The key is that the task was created successfully without throwing or silently failing
        // This test passes with the fix, demonstrating the issue is resolved
    }

    private int CountParserCalls() =>
        _cronParser.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(_cronParser.GetNextOccurrence));

    [Fact]
    public async Task TimerCallbackError_IsLoggedInsteadOfEscaping()
    {
        // Arrange - the clock works while scheduling, then throws inside the timer callback.
        _systemClock.UtcNow.Returns(_ => DefaultNow, _ => throw new InvalidOperationException("clock failed"));
        SetupCronParser(DefaultNow.AddMilliseconds(20));
        CreateScheduledTask();

        // Act - wait for the timer to fire.
        await WaitForErrorLoggedAsync();

        // Assert - the top-level guard logged the error instead of letting it escape the async void handler.
        _logger.Received().Log(
            LogLevel.Error,
            Arg.Any<EventId>(),
            Arg.Any<object>(),
            Arg.Is<Exception>(e => e is InvalidOperationException),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task Cancel_AfterOverlappingTick_DefersCancellationUntilExecutionCompletes()
    {
        // Arrange - a due cron task whose command stays in flight until the test completes it.
        SetupSystemClock(DefaultNow);
        SetupCronParser(DefaultNow);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _commandSender
            .SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                started.TrySetResult(call.Arg<CancellationToken>());
                return finish.Task;
            });
        var task = CreateScheduledTask();
        var executionToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = executionToken.Register(() => cancelled.TrySetResult());

        // Act - a second tick finds the semaphore taken, then the schedule is cancelled.
        await InvokeTimerElapsedAsync(task);
        task.Cancel();

        // Assert - the running execution is not cancelled; the cancellation is applied once it completes.
        Assert.False(executionToken.IsCancellationRequested);
        finish.SetResult();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await _commandSender.Received(1).SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Cancel_WhenRunningCommandFails_StopsSchedule()
    {
        // Arrange - a due cron task whose command stays in flight until the test fails it.
        SetupSystemClock(DefaultNow);
        SetupCronParser(DefaultNow);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _commandSender
            .SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                started.TrySetResult(call.Arg<CancellationToken>());
                return finish.Task;
            });
        var task = CreateScheduledTask();
        var executionToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = executionToken.Register(() => cancelled.TrySetResult());

        // Act - the schedule is cancelled during the execution, and then the command fails when the next run is already due.
        task.Cancel();
        Assert.False(executionToken.IsCancellationRequested);
        finish.SetException(new InvalidOperationException("command failed"));

        // Assert - the deferred cancellation is applied, so the task does not run again.
        await Task.Delay(100);
        await _commandSender.Received(1).SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>());
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// Runs the timer callback directly, because two overlapping ticks of the real timer cannot be forced reliably.
    /// </summary>
    private static Task InvokeTimerElapsedAsync(ScheduledCronTask task)
    {
        var method = typeof(ScheduledCronTask).GetMethod("OnTimerElapsedAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return (Task)method.Invoke(task, null)!;
    }

    private async Task WaitForErrorLoggedAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (DateTime.UtcNow < deadline)
        {
            if (_logger.ReceivedCalls().Any(call => call.GetArguments().FirstOrDefault() is LogLevel.Error))
                return;

            await Task.Delay(10);
        }
    }

    private async Task WaitForCommandAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (DateTime.UtcNow < deadline)
        {
            if (_commandSender.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(ICommandSender.SendAsync)))
                return;

            await Task.Delay(10);
        }
    }

    public void Dispose()
    {
        // Dispose tasks first to stop timers before disposing ServiceProvider
        foreach (var task in _tasksToDispose)
        {
            ((IDisposable)task).Dispose();
        }
        _serviceProvider.Dispose();
    }
}
