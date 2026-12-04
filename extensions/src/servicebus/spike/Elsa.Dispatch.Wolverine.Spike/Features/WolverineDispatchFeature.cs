using Elsa.Alterations.Core.Contracts;
using Elsa.Caching.Distributed.Features;
using Elsa.Dispatch.Wolverine.Spike.Handlers;
using Elsa.Dispatch.Wolverine.Spike.Messages;
using Elsa.Dispatch.Wolverine.Spike.Services;
using Elsa.Extensions;
using Elsa.Features.Abstractions;
using Elsa.Features.Attributes;
using Elsa.Features.Services;
using Elsa.Workflows.Management.Features;
using Elsa.Workflows.Runtime.Features;
using JasperFx;
using JasperFx.CodeGeneration;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;
using Wolverine.ErrorHandling;
using Wolverine.RabbitMQ;

namespace Elsa.Dispatch.Wolverine.Spike.Features;

[DependsOn(typeof(WorkflowRuntimeFeature))]
[DependsOn(typeof(WorkflowManagementFeature))]
[DependsOn(typeof(DistributedCacheFeature))]
public class WolverineDispatchFeature(IModule module) : FeatureBase(module)
{
    public DispatchSpikeOptions Options { get; set; } = new();

    public override void Configure()
    {
        Module.Configure<WorkflowRuntimeFeature>(runtime =>
        {
            runtime.InnerWorkflowDispatcher = sp => sp.GetRequiredService<WolverineWorkflowDispatcher>();
            runtime.WorkflowDispatcher = sp => sp.GetRequiredService<WolverineWorkflowDispatcher>();
            runtime.StimulusDispatcher = sp => sp.GetRequiredService<WolverineStimulusDispatcher>();
            runtime.WorkflowCancellationDispatcher = sp => sp.GetRequiredService<WolverineWorkflowCancellationDispatcher>();
        });

        Module.Use<DistributedCacheFeature>(cache =>
            cache.WithChangeTokenSignalPublisher(sp => sp.GetRequiredService<WolverineChangeTokenSignalPublisher>()));
    }

    public override void Apply()
    {
        var options = Options;
        Services.AddSingleton(options);
        Services.AddSingleton<TenantHeaderScope>();
        Services.AddSingleton<WolverineWorkflowDispatcher>();
        Services.AddSingleton<WolverineStimulusDispatcher>();
        Services.AddSingleton<WolverineWorkflowCancellationDispatcher>();
        Services.AddSingleton<WolverineAlterationJobDispatcher>();
        Services.AddSingleton<WolverineChangeTokenSignalPublisher>();
        Services.AddSingleton<IAlterationJobDispatcher>(sp => sp.GetRequiredService<WolverineAlterationJobDispatcher>());
        Services.AddNotificationHandlersFrom<WolverineWorkflowDefinitionNotificationsHandler>();

        Services.AddWolverine(ExtensionDiscovery.ManualOnly, opts => ConfigureWolverine(opts, options));
    }

    /// <summary>
    /// Explicit handler registration only. Conventional discovery is off. Runtime (Dynamic) codegen is accepted
    /// because this feature lives in a library and Elsa shells are not the Wolverine application assembly.
    /// </summary>
    public static void ConfigureWolverine(WolverineOptions opts, DispatchSpikeOptions options)
    {
        opts.ServiceName = $"elsa-wolverine-{options.NodeId}";
        opts.ApplicationAssembly = typeof(WolverineDispatchFeature).Assembly;
        opts.Durability.Mode = DurabilityMode.Solo;
        opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Dynamic;
        opts.CodeGeneration.GeneratedNamespace = $"Internal.Generated.ElsaWolverine_{SanitizeIdentifier(options.NodeId)}";
        opts.UseRuntimeCompilation();

        opts.Discovery.DisableConventionalDiscovery()
            .IncludeType<DispatchWorkflowDefinitionHandler>()
            .IncludeType<DispatchWorkflowInstanceHandler>()
            .IncludeType<DispatchStimulusHandler>()
            .IncludeType<RunAlterationJobHandler>()
            .IncludeType<CancelWorkflowHandler>()
            .IncludeType<TriggerChangeTokenSignalHandler>()
            .IncludeType<WorkflowDefinitionPublishedHandler>();

        opts.OnException<UnknownTenantException>().MoveToErrorQueue();
        opts.OnException<Exception>().RetryTimes(options.RetryCount).Then.MoveToErrorQueue();

        var deadLetter = new DeadLetterQueue(options.ErrorQueueName, DeadLetterQueueMode.Native);
        opts.UseRabbitMq(new Uri(options.RabbitMqConnectionString))
            .DisableDeadLetterQueueing()
            .CustomizeDeadLetterQueueing(deadLetter)
            .DeclareExchange(options.BroadcastExchangeName, exchange =>
            {
                exchange.ExchangeType = ExchangeType.Fanout;
                exchange.BindQueue(options.BroadcastQueueName, string.Empty);
            })
            .AutoProvision();

        opts.PublishMessage<DispatchWorkflowDefinitionMessage>().ToRabbitQueue(options.WorkQueueName);
        opts.PublishMessage<DispatchWorkflowInstanceMessage>().ToRabbitQueue(options.WorkQueueName);
        opts.PublishMessage<DispatchStimulusMessage>().ToRabbitQueue(options.WorkQueueName);
        opts.PublishMessage<RunAlterationJobMessage>().ToRabbitQueue(options.WorkQueueName);
        opts.ListenToRabbitQueue(options.WorkQueueName).DeadLetterQueueing(deadLetter);

        Action<IRabbitMqBindableExchange> bindBroadcast = exchange =>
        {
            exchange.ExchangeType = ExchangeType.Fanout;
            exchange.BindQueue(options.BroadcastQueueName, string.Empty);
        };
        opts.PublishMessage<CancelWorkflowMessage>().ToRabbitExchange(options.BroadcastExchangeName, bindBroadcast);
        opts.PublishMessage<TriggerChangeTokenSignalMessage>().ToRabbitExchange(options.BroadcastExchangeName, bindBroadcast);
        opts.PublishMessage<WorkflowDefinitionPublishedMessage>().ToRabbitExchange(options.BroadcastExchangeName, bindBroadcast);
        opts.ListenToRabbitQueue(options.BroadcastQueueName, queue =>
        {
            queue.AutoDelete = true;
            queue.IsExclusive = false;
            queue.IsDurable = false;
        }).DisableDeadLetterQueueing();
    }

    private static string SanitizeIdentifier(string value)
    {
        var chars = value.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray();
        return chars.Length == 0 || char.IsDigit(chars[0]) ? "n" + new string(chars) : new string(chars);
    }
}
