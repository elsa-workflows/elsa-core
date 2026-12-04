using Elsa.Alterations.Core.Contracts;
using Elsa.Caching;
using Elsa.Caching.Distributed.Contracts;
using Elsa.Common.Features;
using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Dispatch.Spike.Tests.Infrastructure;

public sealed class ElsaNode : IAsyncDisposable
{
    private int _disposed;

    private ElsaNode(IHost host, string nodeId, DispatchProbe probe)
    {
        Host = host;
        NodeId = nodeId;
        Probe = probe;
    }

    public IHost Host { get; }
    public string NodeId { get; }
    public DispatchProbe Probe { get; }
    public IServiceProvider Services => Host.Services;

    public IWorkflowDispatcher WorkflowDispatcher => Services.GetRequiredService<IWorkflowDispatcher>();
    public IStimulusDispatcher StimulusDispatcher => Services.GetRequiredService<IStimulusDispatcher>();
    public IWorkflowCancellationDispatcher CancellationDispatcher => Services.GetRequiredService<IWorkflowCancellationDispatcher>();
    public IAlterationJobDispatcher AlterationJobDispatcher => Services.GetRequiredService<IAlterationJobDispatcher>();
    public IChangeTokenSignalPublisher ChangeTokenPublisher => Services.GetRequiredService<IChangeTokenSignalPublisher>();
    public IChangeTokenSignalInvoker ChangeTokenInvoker => Services.GetRequiredService<IChangeTokenSignalInvoker>();
    public INotificationSender NotificationSender => Services.GetRequiredService<INotificationSender>();
    public ITenantAccessor TenantAccessor => Services.GetRequiredService<ITenantAccessor>();

    public static async Task<ElsaNode> StartAsync(
        NodeAdapterSettings settings,
        DispatchProbe probe,
        ConfigureDispatchAdapter configureAdapter,
        CancellationToken cancellationToken = default)
    {
        var nodeId = settings.NodeId;
        var host = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
            .ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.SetMinimumLevel(LogLevel.Warning);
            })
            .ConfigureServices(services =>
            {
                services.AddElsa(elsa =>
                {
                    elsa.UseWorkflowRuntime();
                    elsa.UseDistributedCache();
                    elsa.Configure<MultitenancyFeature>(tenants => tenants.UseTenantsProvider(_ => new SpikeTenantsProvider()));
                    configureAdapter(elsa, settings);
                });

                services.AddSingleton<IWorkflowRuntime>(sp =>
                    new RecordingWorkflowRuntime(probe, nodeId, sp.GetRequiredService<ITenantAccessor>()));
                services.AddSingleton<IStimulusSender>(sp =>
                    new RecordingStimulusSender(probe, nodeId, sp.GetRequiredService<ITenantAccessor>()));
                services.AddSingleton<IAlterationJobRunner>(sp =>
                    new RecordingAlterationJobRunner(probe, nodeId, sp.GetRequiredService<ITenantAccessor>()));
                services.AddSingleton<IWorkflowDefinitionActivityRegistryUpdater>(_ =>
                    new RecordingRegistryUpdater(probe, nodeId));
            })
            .Build();

        await host.StartAsync(cancellationToken);
        return new ElsaNode(host, nodeId, probe);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        try
        {
            await Host.StopAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // Host may already be stopping after a mid-handler crash.
        }

        try
        {
            await Task.Run(Host.Dispose).WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            // Dispose can block on an in-flight handler; the competing node still redelivers.
        }
    }
}
