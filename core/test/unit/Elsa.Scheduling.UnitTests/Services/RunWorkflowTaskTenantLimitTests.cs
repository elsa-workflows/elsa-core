using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Scheduling.Tasks;
using Elsa.Workflows;
using Elsa.Workflows.Exceptions;
using Elsa.Workflows.Models;
using Elsa.Common.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Commands;
using Elsa.Workflows.Runtime.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Elsa.Scheduling.UnitTests.Services;

public class RunWorkflowTaskTenantLimitTests
{
    [Fact]
    public async Task Execute_TenantLimitFault_DefersScheduledStartInsteadOfDroppingIt()
    {
        var client = Substitute.For<IWorkflowClient>();
        client.CreateAndRunInstanceAsync(Arg.Any<CreateAndRunWorkflowInstanceRequest>(), Arg.Any<CancellationToken>())
            .Returns<Task<RunWorkflowInstanceResponse>>(_ => throw new FaultException(
                RuntimeFaultCodes.TenantExecutionLimitExceeded, RuntimeFaultCategories.Dispatch, DefaultFaultTypes.System, "at limit"));
        var runtime = Substitute.For<IWorkflowRuntime>();
        runtime.CreateClientAsync(Arg.Any<CancellationToken>()).Returns(new ValueTask<IWorkflowClient>(client));

        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns("tenant-a");

        DispatchCreateAndRunWorkflowCommand? deferred = null;
        var resent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commandSender = Substitute.For<ICommandSender>();
        commandSender.SendAsync(Arg.Any<DispatchCreateAndRunWorkflowCommand>(), Arg.Any<ICommandStrategy>(), Arg.Any<IDictionary<object, object>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                deferred = call.Arg<DispatchCreateAndRunWorkflowCommand>();
                resent.TrySetResult();
                return Task.CompletedTask;
            });

        var services = new ServiceCollection();
        services.AddSingleton(runtime);
        services.AddSingleton(tenantAccessor);
        services.AddSingleton<ITenantExecutionTracker>(new InMemoryTenantExecutionTracker());
        services.AddSingleton(commandSender);
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<RunWorkflowTask>>(NullLogger<RunWorkflowTask>.Instance);
        services.AddSingleton<TimeProvider>(new ImmediateTimeProvider());
        await using var provider = services.BuildServiceProvider();

        var request = new ScheduleNewWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId("definition-1", VersionOptions.Published),
            TriggerActivityId = "timer-1",
            CorrelationId = "correlation-1"
        };

        await new RunWorkflowTask(request).ExecuteAsync(new TaskExecutionContext(provider, CancellationToken.None));

        // The spent schedule does not lose the occurrence: the same start is re-queued in the
        // background with its definition handle preserved.
        await resent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(deferred);
        Assert.Equal("definition-1", deferred.Request.WorkflowDefinitionHandle.DefinitionId);
        Assert.Equal("timer-1", deferred.Request.TriggerActivityId);
        Assert.Equal("correlation-1", deferred.Request.CorrelationId);
    }

    private sealed class ImmediateTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            callback(state);
            return Substitute.For<ITimer>();
        }
    }
}
