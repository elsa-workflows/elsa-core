using System.Reflection;
using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Scheduling.Commands;
using Elsa.Scheduling.Options;
using Elsa.Scheduling.Schedules;
using Elsa.Scheduling.Services;
using Elsa.Scheduling.Tasks;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OptionsFactory = Microsoft.Extensions.Options.Options;

namespace Elsa.Scheduling.UnitTests.Services;

/// <summary>
/// <see cref="LocalScheduler"/> must restore the scheduling tenant when a timer fires,
/// because timers are created under <see cref="ExecutionContext.SuppressFlow"/>.
/// </summary>
public class LocalSchedulerTenantRestoreTests : IDisposable
{
    private static readonly DateTimeOffset DefaultNow = new(2025, 11, 06, 22, 50, 00, 0, TimeSpan.Zero);

    private readonly ServiceProvider _serviceProvider;
    private readonly ITenantAccessor _tenantAccessor;
    private readonly LocalScheduler _scheduler;

    public LocalSchedulerTenantRestoreTests()
    {
        var services = new ServiceCollection();
        var systemClock = Substitute.For<ISystemClock>();
        systemClock.UtcNow.Returns(DefaultNow);
        services.AddSingleton(systemClock);
        services.AddLogging();
        services.AddSingleton(OptionsFactory.Create(new SchedulingOptions
        {
            MinimumPastDueScheduleDelay = TimeSpan.FromMilliseconds(10),
            PastDueScheduleStaggerInterval = TimeSpan.FromMilliseconds(25),
            PastDueScheduleStaggerWindow = TimeSpan.FromMilliseconds(100)
        }));
        services.AddSingleton<PastDueScheduleStaggerer>();
        services.AddSingleton<ITenantAccessor, DefaultTenantAccessor>();
        services.AddSingleton<ICommandSender, ExecuteScheduledTaskCommandSender>();
        _serviceProvider = services.BuildServiceProvider();
        _tenantAccessor = _serviceProvider.GetRequiredService<ITenantAccessor>();
        _scheduler = new LocalScheduler(_serviceProvider, _tenantAccessor, _serviceProvider.GetRequiredService<ILogger<LocalScheduler>>());
    }

    [Fact]
    public async Task ScheduleAsync_UnderTenantAAndActiveScope_RestoresTenantAndClearsWorkflowExecutionScope()
    {
        // Arrange
        string? tenantIdWhenFired = null;
        WorkflowExecutionScope? scopeWhenFired = null;
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = new DelegateTask(_ =>
        {
            tenantIdWhenFired = _tenantAccessor.Tenant?.Id;
            scopeWhenFired = GetAmbientWorkflowExecutionScope();
            fired.TrySetResult();
            return ValueTask.CompletedTask;
        });
        var tenantA = new Tenant { Id = "A", Name = "A" };

        // Act
        using (WorkflowExecutionScope.Begin("9355-timer-tenant-restore"))
        using (_tenantAccessor.PushContext(tenantA))
        {
            Assert.NotNull(GetAmbientWorkflowExecutionScope());
            Assert.Equal("A", _tenantAccessor.Tenant?.Id);
            await _scheduler.ScheduleAsync("tenant-a-delay", task, new SpecificInstantSchedule(DefaultNow), CancellationToken.None);
            await fired.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // Assert
        Assert.Equal("A", tenantIdWhenFired);
        Assert.Null(scopeWhenFired);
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
        _scheduler.ClearScheduleAsync("tenant-a-delay").AsTask().GetAwaiter().GetResult();
        Thread.Sleep(10);
        _serviceProvider.Dispose();
    }

    /// <summary>
    /// Invokes <see cref="ITask.ExecuteAsync"/> for <see cref="RunScheduledTask"/> so the
    /// tenant-restoring decorator runs the same way the production command handler does.
    /// </summary>
    private sealed class ExecuteScheduledTaskCommandSender(IServiceProvider services) : ICommandSender
    {
        public Task SendAsync(ICommand command, CancellationToken cancellationToken = default)
        {
            if (command is RunScheduledTask run)
                return run.Task.ExecuteAsync(new TaskExecutionContext(services, cancellationToken)).AsTask();

            return Task.CompletedTask;
        }

        public Task SendAsync(ICommand command, ICommandStrategy? strategy, CancellationToken cancellationToken = default) =>
            SendAsync(command, cancellationToken);

        public Task SendAsync(ICommand command, ICommandStrategy? strategy, IDictionary<object, object> headers, CancellationToken cancellationToken = default) =>
            SendAsync(command, cancellationToken);

        public Task<T> SendAsync<T>(ICommand<T> command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<T> SendAsync<T>(ICommand<T> command, IDictionary<object, object> headers, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<T> SendAsync<T>(ICommand<T> command, ICommandStrategy? strategy, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<T> SendAsync<T>(ICommand<T> command, ICommandStrategy? strategy, IDictionary<object, object> headers, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
