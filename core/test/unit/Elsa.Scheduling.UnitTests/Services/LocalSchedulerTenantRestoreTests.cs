using System.Reflection;
using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Mediator.Middleware.Command;
using Elsa.Mediator.Middleware.Command.Contracts;
using Elsa.Scheduling.Handlers;
using Elsa.Scheduling.Options;
using Elsa.Scheduling.Schedules;
using Elsa.Scheduling.Services;
using Elsa.Scheduling.Tasks;
using Elsa.Tenants.Mediator.Middleware;
using Elsa.Tenants.Options;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OptionsFactory = Microsoft.Extensions.Options.Options;

namespace Elsa.Scheduling.UnitTests.Services;

/// <summary>
/// <see cref="LocalScheduler"/> must restore the scheduling tenant around <c>SendAsync</c>
/// so <see cref="TenantPropagatingMiddleware"/> sees it after <see cref="ExecutionContext.SuppressFlow"/>.
/// </summary>
public class LocalSchedulerTenantRestoreTests : IDisposable
{
    private static readonly DateTimeOffset DefaultNow = new(2025, 11, 06, 22, 50, 00, 0, TimeSpan.Zero);

    private readonly List<IDisposable> _disposables = [];

    [Theory]
    [InlineData("SpecificInstant")]
    [InlineData("Recurring")]
    [InlineData("Cron")]
    public async Task ScheduleAsync_UnderTenantAAndRejectUnresolvedTenants_RestoresTenantAndClearsWorkflowExecutionScope(string scheduleType)
    {
        // Arrange
        var tenantA = new Tenant { Id = "A", Name = "A" };
        var (scheduler, tenantAccessor) = CreateScheduler();

        string? tenantIdWhenFired = null;
        WorkflowExecutionScope? scopeWhenFired = null;
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = new DelegateTask(_ =>
        {
            tenantIdWhenFired = tenantAccessor.Tenant?.Id;
            scopeWhenFired = GetAmbientWorkflowExecutionScope();
            fired.TrySetResult();
            return ValueTask.CompletedTask;
        });

        ISchedule schedule = scheduleType switch
        {
            "SpecificInstant" => new SpecificInstantSchedule(DefaultNow),
            "Recurring" => new RecurringSchedule(DefaultNow, TimeSpan.FromMinutes(5)),
            "Cron" => new CronSchedule("0 */5 * * * *"),
            _ => throw new ArgumentOutOfRangeException(nameof(scheduleType), scheduleType, null)
        };

        // Act
        using (WorkflowExecutionScope.Begin("9355-timer-tenant-restore"))
        using (tenantAccessor.PushContext(tenantA))
        {
            Assert.NotNull(GetAmbientWorkflowExecutionScope());
            Assert.Equal("A", tenantAccessor.Tenant?.Id);

            await scheduler.ScheduleAsync("tenant-restore", task, schedule, CancellationToken.None);
            await fired.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // Assert
        Assert.Equal("A", tenantIdWhenFired);
        Assert.Null(scopeWhenFired);
    }

    [Fact]
    public async Task ScheduleAsync_UnderNullTenant_RunsWithNullTenantAndClearsWorkflowExecutionScope()
    {
        // Arrange
        var (scheduler, tenantAccessor) = CreateScheduler(rejectUnresolvedTenants: false);

        string? tenantIdWhenFired = null;
        WorkflowExecutionScope? scopeWhenFired = null;
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = new DelegateTask(_ =>
        {
            tenantIdWhenFired = tenantAccessor.Tenant?.Id;
            scopeWhenFired = GetAmbientWorkflowExecutionScope();
            fired.TrySetResult();
            return ValueTask.CompletedTask;
        });

        // Act
        using (WorkflowExecutionScope.Begin("9355-timer-tenant-restore"))
        {
            Assert.NotNull(GetAmbientWorkflowExecutionScope());
            Assert.Null(tenantAccessor.Tenant);

            await scheduler.ScheduleAsync("tenant-restore", task, new SpecificInstantSchedule(DefaultNow), CancellationToken.None);
            await fired.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // Assert
        Assert.Null(tenantIdWhenFired);
        Assert.Null(scopeWhenFired);
    }

    private (LocalScheduler Scheduler, ITenantAccessor TenantAccessor) CreateScheduler(bool rejectUnresolvedTenants = true)
    {
        var services = new ServiceCollection();
        var systemClock = Substitute.For<ISystemClock>();
        systemClock.UtcNow.Returns(DefaultNow);
        services.AddSingleton(systemClock);
        var cronParser = Substitute.For<ICronParser>();
        cronParser.GetNextOccurrence(Arg.Any<string>()).Returns(DefaultNow);
        services.AddSingleton(cronParser);
        services.AddLogging();
        services.AddSingleton(OptionsFactory.Create(new SchedulingOptions
        {
            MinimumPastDueScheduleDelay = TimeSpan.FromMilliseconds(10),
            PastDueScheduleStaggerInterval = TimeSpan.FromMilliseconds(25),
            PastDueScheduleStaggerWindow = TimeSpan.FromMilliseconds(100)
        }));
        services.AddSingleton<PastDueScheduleStaggerer>();
        services.AddSingleton<ITenantAccessor, DefaultTenantAccessor>();
        services.AddSingleton<ITenantScopeFactory, DefaultTenantScopeFactory>();
        var tenantService = Substitute.For<ITenantService>();
        tenantService.FindAsync("A", Arg.Any<CancellationToken>()).Returns(new Tenant { Id = "A", Name = "A" });
        tenantService.FindAsync(string.Empty, Arg.Any<CancellationToken>()).Returns(Tenant.Default);
        services.AddSingleton(tenantService);
        services.AddSingleton(OptionsFactory.Create(new MultitenancyOptions { RejectUnresolvedTenants = rejectUnresolvedTenants }));
        services.AddMediator();
        services.AddCommandHandler<RunScheduledTaskHandler>();

        var serviceProvider = services.BuildServiceProvider();
        _disposables.Add(serviceProvider);
        serviceProvider.GetRequiredService<ICommandPipeline>().Setup(pipeline => pipeline.UseMiddleware<TenantPropagatingMiddleware>(0));

        var tenantAccessor = serviceProvider.GetRequiredService<ITenantAccessor>();
        var scheduler = new LocalScheduler(serviceProvider, tenantAccessor, serviceProvider.GetRequiredService<ILogger<LocalScheduler>>());
        _disposables.Add(new ClearSchedule(scheduler, "tenant-restore"));
        return (scheduler, tenantAccessor);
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
        foreach (var disposable in Enumerable.Reverse(_disposables))
            disposable.Dispose();

        Thread.Sleep(10);
    }

    private sealed class ClearSchedule(LocalScheduler scheduler, string name) : IDisposable
    {
        public void Dispose() => scheduler.ClearScheduleAsync(name).AsTask().GetAwaiter().GetResult();
    }
}
