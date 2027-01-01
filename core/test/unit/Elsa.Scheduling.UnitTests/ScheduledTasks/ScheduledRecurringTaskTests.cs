using System.Reflection;
using Elsa.Common;
using Elsa.Mediator.Contracts;
using Elsa.Scheduling.ScheduledTasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Elsa.Scheduling.UnitTests.ScheduledTasks;

/// <summary>
/// Tests for ScheduledRecurringTask to ensure recurring tasks handle edge cases correctly.
/// </summary>
public class ScheduledRecurringTaskTests : IDisposable
{
    private static readonly DateTimeOffset DefaultNow = new(2025, 11, 06, 22, 50, 00, 0, TimeSpan.Zero);
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(5);

    private readonly ServiceProvider _serviceProvider;
    private readonly ICommandSender _commandSender;
    private readonly ISystemClock _systemClock;
    private readonly ILogger<ScheduledRecurringTask> _logger;
    private readonly List<ScheduledRecurringTask> _tasksToDispose = new();

    public ScheduledRecurringTaskTests()
    {
        var services = new ServiceCollection();
        _systemClock = Substitute.For<ISystemClock>();
        _logger = Substitute.For<ILogger<ScheduledRecurringTask>>();

        _commandSender = Substitute.For<ICommandSender>();
        services.AddSingleton(_commandSender);
        _serviceProvider = services.BuildServiceProvider();
    }

    private ScheduledRecurringTask CreateScheduledTask(
        DateTimeOffset? startAt = null,
        TimeSpan? interval = null,
        ISystemClock? systemClock = null)
    {
        var task = Substitute.For<ITask>();
        var scheduledTask = new ScheduledRecurringTask(
            task,
            startAt ?? DefaultNow.AddMinutes(5),
            interval ?? DefaultInterval,
            systemClock ?? _systemClock,
            _serviceProvider.CreateScope().ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            _logger
        );
        _tasksToDispose.Add(scheduledTask);
        return scheduledTask;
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
        var startAt = DefaultNow.AddTicks(1); // Only 1 tick in the future (100 nanoseconds)

        // Act
        CreateScheduledTask(startAt: startAt);

        // Assert - Verify that no error was logged (timer should be set up successfully)
        AssertNoErrorLogged();
    }

    [Fact]
    public void Schedule_WithIntervalExceedingTimerLimit_ShouldStillSetupTimer()
    {
        // Arrange - System.Timers.Timer rejects intervals greater than int.MaxValue milliseconds.
        SetupSystemClock(DefaultNow);
        var interval = TimeSpan.FromDays(30);

        // Act
        CreateScheduledTask(startAt: DefaultNow + interval, interval: interval);

        // Assert - Verify that no error was logged (timer should be set up successfully)
        AssertNoErrorLogged();
    }

    [Fact]
    public async Task EarlyTimerFire_BeforeTarget_DoesNotRunAndRearmsTowardSameTarget()
    {
        SetupSystemClock(DefaultNow);
        var startAt = DefaultNow.AddMilliseconds(40);
        var interval = TimeSpan.FromDays(30);

        CreateScheduledTask(startAt: startAt, interval: interval);

        await Task.Delay(150);

        await _commandSender.DidNotReceive().SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>());

        _systemClock.UtcNow.Returns(startAt);
        await WaitForCommandAsync();

        await _commandSender.Received().SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Schedule_WithZeroDelay_ShouldRetryAndSetupTimer()
    {
        // Arrange - simulate a case where the first call returns exactly now
        // but the second call returns a proper future time
        SetupSystemClock(DefaultNow, DefaultNow);
        var startAt = DefaultNow; // First: delay=0

        // Act
        var task = CreateScheduledTask(startAt: startAt);

        // Dispose immediately to prevent timer from firing
        ((IDisposable)task).Dispose();

        // Assert - System clock should be called at least twice (initial + retry)
        // May be called more if timer fires before disposal in rare race conditions
        _ = _systemClock.Received().UtcNow;
        var calls = _systemClock.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "get_UtcNow");
        Assert.True(calls >= 2, $"Expected at least 2 calls to UtcNow, but got {calls}");
    }

    [Fact]
    public void Schedule_WithNegativeDelay_ShouldRetryAndSetupTimer()
    {
        // Arrange - simulate a case where the first call returns a time in the past
        SetupSystemClock(DefaultNow, DefaultNow);
        var startAt = DefaultNow.AddMinutes(-1); // Past time

        // Act
        var task = CreateScheduledTask(startAt: startAt);

        // Dispose immediately to prevent timer from firing
        ((IDisposable)task).Dispose();

        // Assert - System clock should be called at least twice (initial + retry)
        // May be called more if timer fires before disposal in rare race conditions
        _ = _systemClock.Received().UtcNow;
        var calls = _systemClock.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "get_UtcNow");
        Assert.True(calls >= 2, $"Expected at least 2 calls to UtcNow, but got {calls}");
    }

    [Fact]
    public void Schedule_WithPersistentZeroDelay_ShouldLogWarningAndUseMinimumDelay()
    {
        // Arrange - simulate the bug scenario: both attempts return zero/negative delay
        // This can happen if the system clock doesn't advance or if there's clock drift
        SetupSystemClock(DefaultNow);
        var startAt = DefaultNow; // Both calls return exactly now (delay = 0)

        // Act - This should not crash and should set up a timer with minimum delay
        var task = CreateScheduledTask(startAt: startAt);

        // Dispose immediately to prevent timer from firing and recursing
        ((IDisposable)task).Dispose();
        Thread.Sleep(5); // Brief wait to ensure disposal completes

        // Assert - Should call UtcNow at least twice (initial + retry)
        // May be called more if timer fires before disposal
        _ = _systemClock.Received().UtcNow;
        var calls = _systemClock.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "get_UtcNow");
        Assert.True(calls >= 2, $"Expected at least 2 calls to UtcNow, but got {calls}");
        AssertWarningLogged();
    }

    [Fact]
    public void Schedule_WithNegativeDelayAfterRetry_ShouldLogWarningAndUseMinimumDelay()
    {
        // Arrange - simulate a case where even after retry, delay is negative
        // This could happen due to system clock adjustments
        SetupSystemClock(DefaultNow, DefaultNow);
        var startAt = DefaultNow.AddMilliseconds(-100); // Negative delay

        // Act - Should handle negative delay gracefully
        var task = CreateScheduledTask(startAt: startAt);

        // Dispose immediately to prevent timer from firing
        ((IDisposable)task).Dispose();

        // Assert - Should log a warning and still set up timer
        AssertWarningLogged();
    }

    [Fact]
    public void DisposeDuringTimerCallback_ShouldNotCrash()
    {
        // Arrange - set up a very short delay so timer fires quickly
        SetupSystemClock(DefaultNow);
        var startAt = DefaultNow; // Will use 1ms minimum delay

        // Act - Create task and immediately dispose it (simulating race condition)
        var task = CreateScheduledTask(startAt: startAt);
        Thread.Sleep(5); // Give timer a chance to start firing
        ((IDisposable)task).Dispose();
        Thread.Sleep(10); // Give any in-flight callbacks time to complete

        // Assert - Should not crash (implicit - test passes if no exception thrown)
    }

    [Fact]
    public async Task TimerCallbackError_IsLoggedInsteadOfEscaping()
    {
        // Arrange - the clock works while scheduling, then throws inside the timer callback.
        _systemClock.UtcNow.Returns(_ => DefaultNow, _ => throw new InvalidOperationException("clock failed"));
        CreateScheduledTask(startAt: DefaultNow.AddMilliseconds(20));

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
        // Arrange - a due recurring task whose command stays in flight until the test completes it.
        var now = DefaultNow;
        _systemClock.UtcNow.Returns(_ => now);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _commandSender
            .SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                started.TrySetResult(call.Arg<CancellationToken>());
                return finish.Task;
            });
        var task = CreateScheduledTask(startAt: DefaultNow);
        var executionToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = executionToken.Register(() => cancelled.TrySetResult());

        // Act - a tick for the next interval finds the semaphore taken, then the schedule is cancelled.
        now = DefaultNow + DefaultInterval;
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
        // Arrange - a due recurring task whose command stays in flight until the test fails it.
        var now = DefaultNow;
        _systemClock.UtcNow.Returns(_ => now);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _commandSender
            .SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                started.TrySetResult(call.Arg<CancellationToken>());
                return finish.Task;
            });
        var task = CreateScheduledTask(startAt: DefaultNow);
        var executionToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = executionToken.Register(() => cancelled.TrySetResult());

        // Act - the schedule is cancelled during the execution, and then the command fails when the next run is already due.
        task.Cancel();
        Assert.False(executionToken.IsCancellationRequested);
        now = DefaultNow + DefaultInterval;
        finish.SetException(new InvalidOperationException("command failed"));

        // Assert - the deferred cancellation is applied, so the task does not run again.
        await Task.Delay(100);
        await _commandSender.Received(1).SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>());
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// Runs the timer callback directly, because two overlapping ticks of the real timer cannot be forced reliably.
    /// </summary>
    private static Task InvokeTimerElapsedAsync(ScheduledRecurringTask task)
    {
        var method = typeof(ScheduledRecurringTask).GetMethod("OnTimerElapsedAsync", BindingFlags.Instance | BindingFlags.NonPublic);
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
