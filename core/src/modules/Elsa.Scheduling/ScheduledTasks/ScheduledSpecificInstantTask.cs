using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Scheduling.Options;
using Elsa.Scheduling.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Timer = System.Timers.Timer;
using OptionsFactory = Microsoft.Extensions.Options.Options;

namespace Elsa.Scheduling.ScheduledTasks;

/// <summary>
/// A task that is scheduled to execute at a specific instant.
/// </summary>
public class ScheduledSpecificInstantTask : IScheduledTask, IDisposable
{
    private static readonly PastDueScheduleStaggerer DefaultPastDueScheduleStaggerer = new(OptionsFactory.Create(new SchedulingOptions()));
    private readonly ITask _task;
    private readonly ISystemClock _systemClock;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ScheduledSpecificInstantTask> _logger;
    private readonly PastDueScheduleStaggerer _pastDueScheduleStaggerer;
    private readonly Tenant? _tenant;
    private readonly DateTimeOffset _startAt;
    private readonly CancellationTokenSource _cancellationTokenSource;
    private readonly CancellationToken _cancellationToken;
    private readonly SemaphoreSlim _executionSemaphore = new(1, 1);
    private Timer? _timer;
    private bool _executing;
    private bool _cancellationRequested;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="ScheduledSpecificInstantTask"/>.
    /// </summary>
    public ScheduledSpecificInstantTask(
        ITask task,
        DateTimeOffset startAt,
        ISystemClock systemClock,
        IServiceScopeFactory scopeFactory,
        ILogger<ScheduledSpecificInstantTask> logger)
        : this(task, startAt, systemClock, scopeFactory, logger, DefaultPastDueScheduleStaggerer)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="ScheduledSpecificInstantTask"/>.
    /// </summary>
    public ScheduledSpecificInstantTask(
        ITask task,
        DateTimeOffset startAt,
        ISystemClock systemClock,
        IServiceScopeFactory scopeFactory,
        ILogger<ScheduledSpecificInstantTask> logger,
        PastDueScheduleStaggerer pastDueScheduleStaggerer)
        : this(task, startAt, systemClock, scopeFactory, logger, pastDueScheduleStaggerer, tenant: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="ScheduledSpecificInstantTask"/> that restores
    /// the given tenant around the command sent when the timer fires.
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public ScheduledSpecificInstantTask(
        ITask task,
        DateTimeOffset startAt,
        ISystemClock systemClock,
        IServiceScopeFactory scopeFactory,
        ILogger<ScheduledSpecificInstantTask> logger,
        PastDueScheduleStaggerer pastDueScheduleStaggerer,
        Tenant? tenant)
    {
        _task = task;
        _systemClock = systemClock;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _pastDueScheduleStaggerer = pastDueScheduleStaggerer;
        _tenant = tenant;
        _startAt = startAt;
        _cancellationTokenSource = new();
        // Captured once so the timer callback never reads Token from a disposed source.
        _cancellationToken = _cancellationTokenSource.Token;

        Schedule();
    }

    /// <inheritdoc />
    public void Cancel()
    {
        _timer?.Dispose();

        if (_executing)
        {
            _cancellationRequested = true;
            return;
        }

        _cancellationTokenSource.Cancel();
    }

    private void Schedule()
    {
        var now = _systemClock.UtcNow;
        var delay = _startAt - now;
        var adjustedDelay = _pastDueScheduleStaggerer.GetDelay(delay);

        if (delay <= TimeSpan.Zero)
        {
            _logger.LogDebug("Calculated delay is {Delay} which is not positive. Using catch-up delay of {CatchUpDelay}", delay, adjustedDelay);
        }

        // Suppress flow so the timer does not capture the scheduling burst's ExecutionContext
        // (WorkflowExecutionScope, logging scopes). Otherwise each Delay resume chains a disposed scope.
        using (ExecutionContext.SuppressFlow())
        {
            _timer = new(TimerInterval.Clamp(adjustedDelay).TotalMilliseconds)
            {
                Enabled = true
            };
        }

        _timer.Elapsed += async (_, _) =>
        {
            // An async Elapsed handler is effectively async void: any exception that escapes it crashes the process.
            try
            {
                await OnTimerElapsedAsync();
            }
            catch (Exception e)
            {
                if (!_disposed)
                    _logger.LogError(e, "Unhandled error in scheduled task timer callback");
            }
        };
    }

    internal async Task OnTimerElapsedAsync()
    {
        _timer?.Dispose();
        _timer = null;

        // Check if disposed before proceeding
        if (_disposed) return;

        // System.Timers.Timer cannot handle intervals greater than int.MaxValue milliseconds.
        // For longer delays, keep scheduling capped intervals until the target instant arrives.
        if (_startAt > _systemClock.UtcNow)
        {
            if (_disposed || _cancellationToken.IsCancellationRequested)
                return;

            Schedule();
            return;
        }

        using var scope = _scopeFactory.CreateScope();

        // Check disposed again before running the task
        if (_disposed) return;

        var cancellationToken = _cancellationToken;
        if (!cancellationToken.IsCancellationRequested)
        {
            var acquired = false;
            try
            {
                acquired = await _executionSemaphore.WaitAsync(0, cancellationToken);
                if (!acquired) return;
                _executing = true;
                try
                {
                    await ScheduledTaskTenant.SendAsync(scope.ServiceProvider, _task, _tenant, cancellationToken);
                }
                finally
                {
                    // Apply a deferred cancellation even if the command failed; otherwise the request is lost.
                    if (_cancellationRequested && !_disposed)
                    {
                        _cancellationRequested = false;
                        _cancellationTokenSource.Cancel();
                    }
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Error executing scheduled task");
            }
            finally
            {
                // A tick that did not acquire the semaphore must not clear the flag of the execution that holds it.
                if (acquired)
                {
                    _executing = false;
                    if (!_disposed)
                        _executionSemaphore.Release();
                }
            }
        }
    }

    void IDisposable.Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _cancellationTokenSource.Dispose();
        _executionSemaphore.Dispose();
    }
}
