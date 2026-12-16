using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures.Handlers;
using Elsa.ServiceBus.Rebus.UnitTests.ShellFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Broadcast;

/// <summary>
/// One running host instance of a shell: its own service provider, work bus and broadcast bus, started by the lifecycle
/// handler. Instances that share an <see cref="InMemNetwork"/> reach each other like instances that share a broker.
/// </summary>
internal sealed class BroadcastInstance : IAsyncDisposable
{
    public const string QueueNamePrefix = "shared";

    private readonly RebusShellLifecycleHandler _lifecycle;

    private BroadcastInstance(ServiceProvider provider)
    {
        Provider = provider;
        Broadcast = provider.GetRequiredService<RebusBroadcastBus>();
        _lifecycle = new RebusShellLifecycleHandler(
            provider.GetRequiredService<RebusWorkBus>(),
            Broadcast,
            NullLogger<RebusShellLifecycleHandler>.Instance);
    }

    public ServiceProvider Provider { get; }
    public RebusBroadcastBus Broadcast { get; }

    /// <summary>Builds an instance without starting its buses, as a shell is during the Default phase before Start.</summary>
    public static BroadcastInstance Create(
        InMemNetwork? network,
        string shellId = "shell-a",
        Action<IServiceCollection>? configureServices = null,
        Action<RebusOptions>? configureOptions = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.Configure<RebusOptions>(o =>
        {
            o.QueueNamePrefix = QueueNamePrefix;
            o.UseInMemory(network ?? new InMemNetwork());
            configureOptions?.Invoke(o);
        });
        TestFeature.Create(shellId).ConfigureServices(services);
        configureServices?.Invoke(services);

        return new BroadcastInstance(services.BuildServiceProvider());
    }

    public static async Task<BroadcastInstance> StartAsync(
        InMemNetwork? network,
        string shellId = "shell-a",
        Action<IServiceCollection>? configureServices = null,
        Action<RebusOptions>? configureOptions = null)
    {
        var instance = Create(network, shellId, configureServices, configureOptions);
        await instance._lifecycle.InitializeAsync();
        return instance;
    }

    public async ValueTask DisposeAsync()
    {
        await _lifecycle.TerminateAsync();
        await Provider.DisposeAsync();
    }
}
