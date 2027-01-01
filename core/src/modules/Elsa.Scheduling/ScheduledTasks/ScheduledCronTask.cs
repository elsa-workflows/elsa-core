using Elsa.Common;
using Elsa.Common.Multitenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Timer = System.Timers.Timer;

namespace Elsa.Scheduling.ScheduledTasks;

/// <summary>
/// A task that is scheduled using a given cron expression.
/// </summary>
public class ScheduledCronTask : IScheduledTask, IDisposable
{
    private readonly ISystemClock _systemClock;
    private readonly ILogger _logger;
    private Timer? _timer;
    private readonly ITask _task;
    private readonly string _cronExpression;
    private readonly ICronParser _cronParser;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Tenant? _tenant;
    private readonly CancellationTokenSource _cancellationTokenSource;
    private readonly CancellationToken _cancellationToken;
    private readonly SemaphoreSlim _executionSemaphore = new(1, 1);
    private DateTimeOffset _nextOccurrence;
    private bool _executing;
    private bool _cancellationRequested;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="ScheduledCronTask"/>.
    /// </summary>
    public ScheduledCronTask(ITask task, string cronExpression, ICronParser cronParser, IServiceScopeFactory scopeFactory, ISystemClock systemClock, ILogger<ScheduledCronTask> logger)
        : this(task, cronExpression, cronParser, scopeFactory, systemClock, logger, tenant: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="ScheduledCronTask"/> that restores
    /// the given tenant around the command sent when the timer fires.
    /// </summary>
    public ScheduledCronTask(ITask task, string cronExpression, ICronParser cronParser, IServiceScopeFactory scopeFactory, ISystemClock systemClock, ILogger<ScheduledCronTask> logger, Tenant? tenant)
    {
        _task = task;
        _cronExpression = cronExpression;
        _cronParser = cronParser;
        _scopeFactory = scopeFactory;
        _systemClock = systemClock;
        _logger = logger;
        _tenant = tenant;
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
        var adjusted = false;

        while (true)
        {
            var now = _systemClock.UtcNow;
            var nextOccurence = _cronParser.GetNextOccurrence(_cronExpression);
            var delay = nextOccurence - now;

            if (!adjusted && delay <= TimeSpan.Zero)
            {
                adjusted = true;
                continue;
            }

            _nextOccurrence = nextOccurence;
            TrySetupTimer(delay);
            break;
        }
    }

    private void TrySetupTimer(TimeSpan delay)
    {
        // Handle edge cases where delay is zero or negative (e.g., due to clock drift, fast execution, or time alignment)
        // Instead of silently returning, use a minimum delay to ensure the timer fires and workflow continues scheduling
        if (delay <= TimeSpan.Zero)
        {
            _logger.LogWarning("Calculated delay is {Delay} which is not positive. Using minimum delay of 1ms to ensure timer fires", delay);
            delay = TimeSpan.FromMilliseconds(1);
        }

        try
        {
            SetupTimer(delay);
        }
        catch (ArgumentException e)
        {
            _logger.LogError(e, "Failed to setup timer for scheduled task");
        }
    }

    private void SetupTimer(TimeSpan delay)
    {
        // Suppress flow so the timer does not capture the scheduling burst's ExecutionContext
        // (WorkflowExecutionScope, logging scopes). Otherwise each resume chains a disposed scope.
        using (ExecutionContext.SuppressFlow())
        {
            _timer = new(TimerInterval.Clamp(delay).TotalMilliseconds)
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

        // Early exit if disposed to prevent accessing disposed resources
        if (_disposed)
            return;

        // System.Timers.Timer cannot handle intervals greater than int.MaxValue milliseconds.
        // For later cron occurrences, keep scheduling capped intervals until the next occurrence arrives.
        if (_nextOccurrence > _systemClock.UtcNow)
        {
            if (_disposed || _cancellationToken.IsCancellationRequested)
                return;

            TrySetupTimer(_nextOccurrence - _systemClock.UtcNow);
            return;
        }

        IServiceScope? scope = null;
        try
        {
            scope = _scopeFactory.CreateScope();
        }
        catch (ObjectDisposedException)
        {
            // Service provider was disposed, exit gracefully
            return;
        }

        using (scope)
        {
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
                catch (ObjectDisposedException)
                {
                    // Semaphore was disposed during execution, exit gracefully
                    return;
                }
                catch (Exception e)
                {
                    // Only log if not disposed to avoid logging after test context is disposed
                    if (!_disposed)
                    {
                        try
                        {
                            _logger.LogError(e, "Error executing scheduled task");
                        }
                        catch
                        {
                            // Ignore logging errors (e.g., when test output is no longer available)
                        }
                    }
                }
                finally
                {
                    // A tick that did not acquire the semaphore must not clear the flag of the execution that holds it.
                    if (acquired)
                    {
                        _executing = false;
                        try
                        {
                            _executionSemaphore.Release();
                        }
                        catch (ObjectDisposedException)
                        {
                            // Semaphore was disposed, ignore
                        }
                    }
                }
            }

            // Check again if disposed before scheduling next execution
            if (!cancellationToken.IsCancellationRequested && !_disposed)
                Schedule();
        }
    }

    void IDisposable.Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _timer?.Dispose();
        _cancellationTokenSource.Dispose();
        _executionSemaphore.Dispose();
    }
}