using Elsa.Alterations.Core.Contracts;
using Elsa.Caching.Distributed.Features;
using Elsa.Common.Multitenancy;
using Elsa.Dispatch.Rebus.Spike.Handlers;
using Elsa.Dispatch.Rebus.Spike.Messages;
using Elsa.Dispatch.Rebus.Spike.Services;
using Elsa.Extensions;
using Elsa.Features.Abstractions;
using Elsa.Features.Attributes;
using Elsa.Features.Services;
using Elsa.Workflows.Management.Features;
using Elsa.Workflows.Runtime.Features;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Config;
using Rebus.Pipeline;
using Rebus.Pipeline.Receive;
using Rebus.Pipeline.Send;
using Rebus.Retry;
using Rebus.Retry.Simple;
using Rebus.Routing.TypeBased;

namespace Elsa.Dispatch.Rebus.Spike.Features;

[DependsOn(typeof(WorkflowRuntimeFeature))]
[DependsOn(typeof(WorkflowManagementFeature))]
[DependsOn(typeof(DistributedCacheFeature))]
public class RebusDispatchFeature(IModule module) : FeatureBase(module)
{
    public DispatchSpikeOptions Options { get; set; } = new();

    public override void Configure()
    {
        Module.Configure<WorkflowRuntimeFeature>(runtime =>
        {
            runtime.InnerWorkflowDispatcher = sp => sp.GetRequiredService<RebusWorkflowDispatcher>();
            runtime.WorkflowDispatcher = sp => sp.GetRequiredService<RebusWorkflowDispatcher>();
            runtime.StimulusDispatcher = sp => sp.GetRequiredService<RebusStimulusDispatcher>();
            runtime.WorkflowCancellationDispatcher = sp => sp.GetRequiredService<RebusWorkflowCancellationDispatcher>();
        });

        Module.Use<DistributedCacheFeature>(cache =>
            cache.WithChangeTokenSignalPublisher(sp => sp.GetRequiredService<RebusChangeTokenSignalPublisher>()));
    }

    public override void Apply()
    {
        var options = Options;
        Services.AddSingleton(options);
        Services.AddSingleton<TenantHeaderScope>();
        Services.AddSingleton<RebusWorkflowDispatcher>();
        Services.AddSingleton<RebusStimulusDispatcher>();
        Services.AddSingleton<RebusWorkflowCancellationDispatcher>();
        Services.AddSingleton<RebusAlterationJobDispatcher>();
        Services.AddSingleton<RebusChangeTokenSignalPublisher>();
        Services.AddSingleton<IAlterationJobDispatcher>(sp => sp.GetRequiredService<RebusAlterationJobDispatcher>());
        Services.AddNotificationHandlersFrom<RebusWorkflowDefinitionNotificationsHandler>();

        Services.AddRebus((configure, provider) => ConfigureWorkBus(configure, options, provider), isDefaultBus: true);
        Services.AddRebus(
            (configure, provider) => ConfigureBroadcastBus(configure, options, provider),
            isDefaultBus: false,
            key: RebusBusKeys.Broadcast,
            onCreated: async bus =>
            {
                await bus.Subscribe<CancelWorkflowMessage>();
                await bus.Subscribe<TriggerChangeTokenSignalMessage>();
                await bus.Subscribe<WorkflowDefinitionPublishedMessage>();
            });

        Services.AddRebusHandler<DispatchWorkflowDefinitionHandler>();
        Services.AddRebusHandler<DispatchWorkflowInstanceHandler>();
        Services.AddRebusHandler<DispatchStimulusHandler>();
        Services.AddRebusHandler<RunAlterationJobHandler>();
        Services.AddRebusHandler<CancelWorkflowHandler>();
        Services.AddRebusHandler<TriggerChangeTokenSignalHandler>();
        Services.AddRebusHandler<WorkflowDefinitionPublishedHandler>();
    }

    private static RebusConfigurer ConfigureWorkBus(RebusConfigurer configure, DispatchSpikeOptions options, IServiceProvider provider)
    {
        return configure
            .Transport(t => t.UseRabbitMq(options.RabbitMqConnectionString, options.WorkQueueName))
            .Routing(r => r.TypeBased()
                .Map<DispatchWorkflowDefinitionMessage>(options.WorkQueueName)
                .Map<DispatchWorkflowInstanceMessage>(options.WorkQueueName)
                .Map<DispatchStimulusMessage>(options.WorkQueueName)
                .Map<RunAlterationJobMessage>(options.WorkQueueName))
            .Options(o => ConfigureRetryAndTenant(o, options, provider));
    }

    private static RebusConfigurer ConfigureBroadcastBus(RebusConfigurer configure, DispatchSpikeOptions options, IServiceProvider provider)
    {
        return configure
            .Transport(t => t.UseRabbitMq(options.RabbitMqConnectionString, options.BroadcastQueueName)
                .InputQueueOptions(queue =>
                {
                    queue.SetDurable(false);
                    queue.SetAutoDelete(true);
                    queue.SetExclusive(true);
                }))
            .Options(o => ConfigureRetryAndTenant(o, options, provider));
    }

    private static void ConfigureRetryAndTenant(OptionsConfigurer o, DispatchSpikeOptions options, IServiceProvider provider)
    {
        var maxAttempts = options.RetryCount + 1;
        SharedDeliveryErrorTracker.Instance.MaxDeliveryAttempts = maxAttempts;
        o.RetryStrategy(errorQueueName: options.ErrorQueueName, maxDeliveryAttempts: maxAttempts);
        o.Register<global::Rebus.Retry.FailFast.IFailFastChecker>(_ => new UnknownTenantFailFastChecker());
        o.Decorate<IErrorTracker>(_ => SharedDeliveryErrorTracker.Instance);
        o.Decorate<IPipeline>(c =>
        {
            var pipeline = c.Get<IPipeline>();
            var tenants = provider.GetRequiredService<TenantHeaderScope>();
            var accessor = provider.GetRequiredService<ITenantAccessor>();
            return new PipelineStepInjector(pipeline)
                .OnReceive(new TenantIncomingStep(tenants), PipelineRelativePosition.Before, typeof(DispatchIncomingMessageStep))
                .OnSend(new TenantOutgoingStep(accessor), PipelineRelativePosition.Before, typeof(SendOutgoingMessageStep));
        });
    }
}
