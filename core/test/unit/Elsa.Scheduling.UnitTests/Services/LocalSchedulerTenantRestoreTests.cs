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

    [Fact]
    public async Task ScheduleAsync_UnderTenantAAndRejectUnresolvedTenants_RestoresTenantAndClearsWorkflowExecutionScope()
    {
        var tenantA = new Tenant { Id = "A", Name = "A" };
        var (tenantId, scope) = await ScheduleAndCaptureWhenTimerFires(tenantA, rejectUnresolvedTenants: true);

        Assert.Equal("A", tenantId);
        Assert.Null(scope);
    }

    [Fact]
    public async Task ScheduleAsync_UnderNullTenant_RunsWithNullTenantAndClearsWorkflowExecutionScope()
    {
        var (tenantId, scope) = await ScheduleAndCaptureWhenTimerFires(tenant: null, rejectUnresolvedTenants: false);

        Assert.Null(tenantId);
        Assert.Null(scope);
    }

    private async Task<(string? TenantId, WorkflowExecutionScope? Scope)> ScheduleAndCaptureWhenTimerFires(Tenant? tenant, bool rejectUnresolvedTenants)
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
        services.AddSingleton<ITenantScopeFactory, DefaultTenantScopeFactory>();
        var tenantService = Substitute.For<ITenantService>();
        tenantService.FindAsync("A", Arg.Any<CancellationToken>()).Returns(tenant);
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

        using (WorkflowExecutionScope.Begin("9355-timer-tenant-restore"))
        using (tenant is null ? null : tenantAccessor.PushContext(tenant))
        {
            Assert.NotNull(GetAmbientWorkflowExecutionScope());
            if (tenant is not null)
                Assert.Equal(tenant.Id, tenantAccessor.Tenant?.Id);
            else
                Assert.Null(tenantAccessor.Tenant);

            await scheduler.ScheduleAsync("tenant-restore", task, new SpecificInstantSchedule(DefaultNow), CancellationToken.None);
            await fired.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        return (tenantIdWhenFired, scopeWhenFired);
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
