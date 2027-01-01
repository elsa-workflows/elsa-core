using System.Reflection;
using Elsa.Common;
using Elsa.Mediator.Contracts;
using Elsa.Scheduling.Options;
using Elsa.Scheduling.ScheduledTasks;
using Elsa.Scheduling.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OptionsFactory = Microsoft.Extensions.Options.Options;

namespace Elsa.Scheduling.UnitTests.ScheduledTasks;

/// <summary>
/// Tests for ScheduledSpecificInstantTask to ensure specific instant tasks handle edge cases correctly.
/// </summary>
public class ScheduledSpecificInstantTaskTests : IDisposable
{
    private static readonly DateTimeOffset DefaultNow = new(2025, 11, 06, 22, 50, 00, 0, TimeSpan.Zero);

    private readonly ServiceProvider _serviceProvider;
    private readonly ICommandSender _commandSender;
    private readonly ISystemClock _systemClock;
    private readonly ILogger<ScheduledSpecificInstantTask> _logger;
    private readonly PastDueScheduleStaggerer _pastDueScheduleStaggerer = new(OptionsFactory.Create(new SchedulingOptions
    {
        MinimumPastDueScheduleDelay = TimeSpan.FromMilliseconds(10),
        PastDueScheduleStaggerInterval = TimeSpan.FromMilliseconds(25),
        PastDueScheduleStaggerWindow = TimeSpan.FromMilliseconds(100)
    }));
    private readonly List<ScheduledSpecificInstantTask> _tasksToDispose = new();

    public ScheduledSpecificInstantTaskTests()
    {
        var services = new ServiceCollection();
        _systemClock = Substitute.For<ISystemClock>();
        _logger = Substitute.For<ILogger<ScheduledSpecificInstantTask>>();

        _commandSender = Substitute.For<ICommandSender>();
        services.AddSingleton(_commandSender);
        _serviceProvider = services.BuildServiceProvider();
    }

    private ScheduledSpecificInstantTask CreateScheduledTask(
        DateTimeOffset? startAt = null,
        ISystemClock? systemClock = null)
    {
        var task = Substitute.For<ITask>();
        var scheduledTask = new ScheduledSpecificInstantTask(
            task,
            startAt ?? DefaultNow.AddMinutes(5),
            systemClock ?? _systemClock,
            _serviceProvider.CreateScope().ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            _logger,
            _pastDueScheduleStaggerer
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

    private void AssertDebugLogged(int expectedCount = 1)
    {
        _logger.Received(expectedCount).Log(
            LogLevel.Debug,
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
    public void Schedule_WithDelayExceedingTimerLimit_ShouldStillSetupTimer()
    {
        // Arrange - System.Timers.Timer rejects intervals greater than int.MaxValue milliseconds.
        SetupSystemClock(DefaultNow);
        var startAt = DefaultNow.AddDays(26);

        // Act
        CreateScheduledTask(startAt: startAt);

        // Assert - Verify that no error was logged (timer should be set up successfully)
        AssertNoErrorLogged();
    }

    [Fact]
    public async Task EarlyTimerFire_BeforeTarget_DoesNotRunAndRearmsTowardSameTarget()
    {
        SetupSystemClock(DefaultNow);
        var startAt = DefaultNow.AddMilliseconds(40);

        CreateScheduledTask(startAt: startAt);

        await Task.Delay(150);

        await _commandSender.DidNotReceive().SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>());

        _systemClock.UtcNow.Returns(startAt);
        await WaitForCommandAsync();

        await _commandSender.Received().SendAsync(Arg.Any<ICommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Schedule_WithZeroDelay_ShouldUseCatchUpDelay()
    {
        // Arrange - simulate a case where startAt is exactly now
        SetupSystemClock(DefaultNow);
        var startAt = DefaultNow; // delay = 0

        // Act - Should adjust to a bounded catch-up delay
        CreateScheduledTask(startAt: startAt);

        AssertDebugLogged();
    }

    [Fact]
    public void Schedule_WithNegativeDelay_ShouldUseCatchUpDelay()
    {
        // Arrange - simulate a case where startAt is in the past
        SetupSystemClock(DefaultNow);
        var startAt = DefaultNow.AddMinutes(-1); // Past time

        // Act - Should adjust to a bounded catch-up delay
        CreateScheduledTask(startAt: startAt);

        AssertDebugLogged();
    }

    [Fact]
    public void Schedule_WithMultiplePastDueTasks_ShouldStaggerCatchUp()
    {
        SetupSystemClock(DefaultNow);

        CreateScheduledTask(startAt: DefaultNow.AddMinutes(-1));
        CreateScheduledTask(startAt: DefaultNow.AddMinutes(-1));
        CreateScheduledTask(startAt: DefaultNow.AddMinutes(-1));

        _logger.Received(1).Log(
            LogLevel.Debug,
            Arg.Any<EventId>(),
            Arg.Is<object>(x => x.ToString()!.Contains("00:00:00.0100000")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
        _logger.Received(1).Log(
            LogLevel.Debug,
            Arg.Any<EventId>(),
            Arg.Is<object>(x => x.ToString()!.Contains("00:00:00.0350000")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
        _logger.Received(1).Log(
            LogLevel.Debug,
            Arg.Any<EventId>(),
            Arg.Is<object>(x => x.ToString()!.Contains("00:00:00.0600000")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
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
        // Arrange - a past-due task whose command stays in flight until the test completes it.
        SetupSystemClock(DefaultNow);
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
    public async Task Cancel_WhenRunningCommandFails_AppliesDeferredCancellation()
    {
        // Arrange - a past-due task whose command stays in flight until the test fails it.
        SetupSystemClock(DefaultNow);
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

        // Act - the schedule is cancelled during the execution, and then the command fails.
        task.Cancel();
        Assert.False(executionToken.IsCancellationRequested);
        finish.SetException(new InvalidOperationException("command failed"));

        // Assert - the deferred cancellation is applied despite the failure.
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// Runs the timer callback directly, because two overlapping ticks of the real timer cannot be forced reliably.
    /// </summary>
    private static Task InvokeTimerElapsedAsync(ScheduledSpecificInstantTask task)
    {
        var method = typeof(ScheduledSpecificInstantTask).GetMethod("OnTimerElapsedAsync", BindingFlags.Instance | BindingFlags.NonPublic);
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
        // Small delay to ensure any timer callbacks have completed
        Thread.Sleep(10);
        _serviceProvider.Dispose();
    }
}
