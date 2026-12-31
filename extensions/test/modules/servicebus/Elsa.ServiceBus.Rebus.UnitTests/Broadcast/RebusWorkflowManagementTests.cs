using Elsa.Mediator.Contracts;
using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Messages;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Notifications;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rebus.Handlers;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Broadcast;

public class RebusWorkflowManagementTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void Feature_RegistersTheNotificationHandlerAndTheBroadcastHandler()
    {
        var services = new ServiceCollection();

        new RebusWorkflowManagementFeature().ConfigureServices(services);

        Assert.Contains(services, x => x.ServiceType == typeof(INotificationHandler) && x.ImplementationType == typeof(WorkflowDefinitionNotificationsHandler));
        Assert.Contains(services, x => x.ServiceType == typeof(IHandleMessages<WorkflowDefinitionPublishedMessage>));
    }

    [Fact]
    public async Task Publishing_AUsableAsActivityDefinition_AddsItToTheRegistryOfEveryInstance()
    {
        var network = new InMemNetwork();
        var firstProbe = new RegistryProbe();
        var secondProbe = new RegistryProbe();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: firstProbe.Configure);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: secondProbe.Configure);

        await Publish(first, "version-1", usableAsActivity: true);

        Assert.Equal("added:version-1", await firstProbe.Updated.Task.WaitAsync(Timeout));
        Assert.Equal("added:version-1", await secondProbe.Updated.Task.WaitAsync(Timeout));
    }

    [Fact]
    public async Task Publishing_ADefinitionThatIsNotUsableAsActivity_RemovesItFromTheRegistryOfEveryInstance()
    {
        var network = new InMemNetwork();
        var firstProbe = new RegistryProbe();
        var secondProbe = new RegistryProbe();
        await using var first = await BroadcastInstance.StartAsync(network, configureServices: firstProbe.Configure);
        await using var second = await BroadcastInstance.StartAsync(network, configureServices: secondProbe.Configure);

        await Publish(first, "version-1", usableAsActivity: false);

        Assert.Equal("removed:version-1", await firstProbe.Updated.Task.WaitAsync(Timeout));
        Assert.Equal("removed:version-1", await secondProbe.Updated.Task.WaitAsync(Timeout));
    }

    private static Task Publish(BroadcastInstance instance, string versionId, bool usableAsActivity)
    {
        var definition = new WorkflowDefinition { Id = versionId, Options = { UsableAsActivity = usableAsActivity } };
        var notification = new WorkflowDefinitionPublished(definition, new AffectedWorkflows([]));
        return new WorkflowDefinitionNotificationsHandler(instance.Broadcast).HandleAsync(notification, CancellationToken.None);
    }

    /// <summary>An activity registry updater that reports what the broadcast handler asked of it.</summary>
    private sealed class RegistryProbe
    {
        public TaskCompletionSource<string> Updated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Configure(IServiceCollection services)
        {
            var updater = Substitute.For<IWorkflowDefinitionActivityRegistryUpdater>();
            updater.AddToRegistry(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                Updated.TrySetResult($"added:{call.Arg<string>()}");
                return Task.CompletedTask;
            });
            updater.When(x => x.RemoveDefinitionVersionFromRegistry(Arg.Any<string>()))
                .Do(call => Updated.TrySetResult($"removed:{call.Arg<string>()}"));

            services.AddSingleton(updater);
            new RebusWorkflowManagementFeature().ConfigureServices(services);
        }
    }
}
