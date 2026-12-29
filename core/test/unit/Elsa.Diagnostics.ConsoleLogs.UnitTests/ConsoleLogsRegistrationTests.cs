using ConsoleLogStreaming.Core;
using ConsoleLogStreaming.Core.Capture;
using ConsoleLogStreaming.Core.Models;
using CShells.Lifecycle;
using Elsa.Diagnostics.ConsoleLogs.Contracts;
using Elsa.Diagnostics.ConsoleLogs.Extensions;
using Elsa.Diagnostics.ConsoleLogs.RealTime;
using Elsa.Diagnostics.ConsoleLogs.Services;
using Elsa.Extensions;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ShellConsoleLogsFeature = Elsa.Diagnostics.ConsoleLogs.ShellFeatures.ConsoleLogsFeature;

namespace Elsa.Diagnostics.ConsoleLogs.UnitTests;

[Collection(ConsoleHostStateCollection.Name)]
public class ConsoleLogsRegistrationTests : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await ConsoleLogStreamingHost.ShutdownAsync();
        ConsoleStreamHook.Uninstall();
    }

    public async Task DisposeAsync()
    {
        await ConsoleLogStreamingHost.ShutdownAsync();
        ConsoleStreamHook.Uninstall();
    }

    [Fact]
    public async Task AddConsoleLogsServices_RegistersConsoleLogPipeline()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddConsoleLogsServices();

        await using var serviceProvider = services.BuildServiceProvider();

        Assert.NotNull(serviceProvider.GetRequiredService<IConsoleLogProvider>());
        Assert.NotNull(serviceProvider.GetRequiredService<IConsoleLogCapture>());
        Assert.NotNull(serviceProvider.GetRequiredService<IElsaConsoleLogHubAuthorizer>());
        Assert.NotNull(serviceProvider.GetRequiredService<ElsaConsoleLogSubscriptionManager>());
        Assert.Same(serviceProvider.GetRequiredService<ConsoleLogContextAccessor>(), serviceProvider.GetRequiredService<IConsoleLogContextAccessor>());
        Assert.Same(serviceProvider.GetRequiredService<ConsoleLogContextAccessor>(), serviceProvider.GetRequiredService<IConsoleLogMetadataAccessor>());
        Assert.Contains(serviceProvider.GetServices<IShellInitializer>(), x => x.GetType() == typeof(ConsoleLogCaptureShellInitializer));
        Assert.Contains(serviceProvider.GetServices<IDrainHandler>(), x => x.GetType() == typeof(ConsoleLogCaptureShellDrainHandler));
        AssertConsoleLogPipelineContributors(serviceProvider);
    }

    [Fact]
    public async Task AddConsoleLogsServices_ShellInitializerStartsCapture()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddConsoleLogsServices();

        await using var serviceProvider = services.BuildServiceProvider();
        var initializer = serviceProvider.GetServices<IShellInitializer>().OfType<ConsoleLogCaptureShellInitializer>().Single();

        await initializer.InitializeAsync(CancellationToken.None);

        try
        {
            var line = $"console-shell-capture-{Guid.NewGuid():N}";
            Console.WriteLine(line);

            var provider = serviceProvider.GetRequiredService<IConsoleLogProvider>();

            await AssertEventuallyAsync(async () =>
            {
                var result = await provider.GetRecentAsync(new()
                {
                    Query = line,
                    Limit = 10
                });

                Assert.Contains(result.Items, x => x.Text.Contains(line, StringComparison.Ordinal));
            });
        }
        finally
        {
            var drainHandler = serviceProvider.GetServices<IDrainHandler>().OfType<ConsoleLogCaptureShellDrainHandler>().Single();
            await drainHandler.DrainAsync(new NoopDrainExtensionHandle(), CancellationToken.None);
        }
    }

    [Fact]
    public async Task AddConsoleLogsHost_RegistersHostedServicesAndCaptureDependencies()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddConsoleLogsHost();

        await using var serviceProvider = services.BuildServiceProvider();
        Assert.NotNull(serviceProvider.GetRequiredService<IConsoleLogCapture>());
        Assert.NotNull(serviceProvider.GetRequiredService<IConsoleLogProvider>());
        Assert.Same(serviceProvider.GetRequiredService<ConsoleLogContextAccessor>(), serviceProvider.GetRequiredService<IConsoleLogContextAccessor>());
        Assert.Same(serviceProvider.GetRequiredService<ConsoleLogContextAccessor>(), serviceProvider.GetRequiredService<IConsoleLogMetadataAccessor>());
        Assert.Contains(serviceProvider.GetServices<IHostedService>(), x => x.GetType().Name == "ConsoleLogCaptureHostedService");
        AssertConsoleLogPipelineContributors(serviceProvider);
    }

    [Fact]
    public void AddConsoleLogsHost_AppliesConfiguration()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddConsoleLogsHost(options => options.RecentCapacity = 17);

        using var serviceProvider = services.BuildServiceProvider();

        Assert.Equal(17, serviceProvider.GetRequiredService<IOptions<ConsoleLogStreaming.Core.Options.ConsoleLogOptions>>().Value.RecentCapacity);
    }

    [Fact]
    public async Task UseConsoleLogs_RegistersCaptureHostedService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        ApplyUseConsoleLogs(services);

        await using var serviceProvider = services.BuildServiceProvider();
        Assert.Single(GetCaptureHostedServices(serviceProvider));
    }

    [Fact]
    public async Task UseConsoleLogs_HostedServiceStartsCapture()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        ApplyUseConsoleLogs(services);

        await using var serviceProvider = services.BuildServiceProvider();
        var hostedService = Assert.Single(GetCaptureHostedServices(serviceProvider));

        await hostedService.StartAsync(CancellationToken.None);
        await AssertCapturedOnceAsync(
            serviceProvider,
            $"classic-console-capture-{Guid.NewGuid():N}",
            () => hostedService.StopAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UseConsoleLogs_AndAddConsoleLogsHost_RegistersSingleHostedServiceAndCapturesOnce(bool hostFirst)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        if (hostFirst)
        {
            services.AddConsoleLogsHost();
        }

        ApplyUseConsoleLogs(services);

        if (!hostFirst)
        {
            services.AddConsoleLogsHost();
        }

        await using var serviceProvider = services.BuildServiceProvider();
        var hostedService = Assert.Single(GetCaptureHostedServices(serviceProvider));

        await hostedService.StartAsync(CancellationToken.None);
        await AssertCapturedOnceAsync(
            serviceProvider,
            $"classic-dual-console-capture-{Guid.NewGuid():N}",
            () => hostedService.StopAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ShellFeature_RegistersInitializerWithoutCaptureHostedService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new ShellConsoleLogsFeature().ConfigureServices(services);

        await using var serviceProvider = services.BuildServiceProvider();
        Assert.Empty(GetCaptureHostedServices(serviceProvider));
        Assert.Contains(serviceProvider.GetServices<IShellInitializer>(), x => x.GetType() == typeof(ConsoleLogCaptureShellInitializer));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddConsoleLogsServices_AndAddConsoleLogsHost_DoNotDuplicateCapturedLines(bool hostFirst)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        if (hostFirst)
        {
            services.AddConsoleLogsHost();
        }

        services.AddConsoleLogsServices();

        if (!hostFirst)
        {
            services.AddConsoleLogsHost();
        }

        await using var serviceProvider = services.BuildServiceProvider();
        var hostedService = Assert.Single(GetCaptureHostedServices(serviceProvider));
        var initializer = serviceProvider.GetServices<IShellInitializer>().OfType<ConsoleLogCaptureShellInitializer>().Single();

        await hostedService.StartAsync(CancellationToken.None);
        await initializer.InitializeAsync(CancellationToken.None);
        await AssertCapturedOnceAsync(
            serviceProvider,
            $"cshells-dual-console-capture-{Guid.NewGuid():N}",
            async () =>
            {
                var drainHandler = serviceProvider.GetServices<IDrainHandler>().OfType<ConsoleLogCaptureShellDrainHandler>().Single();
                await drainHandler.DrainAsync(new NoopDrainExtensionHandle(), CancellationToken.None);
                await hostedService.StopAsync(CancellationToken.None);
            });
    }

    [Fact]
    public async Task DecoratedProvider_AttachesAmbientElsaMetadata()
    {
        await using var serviceProvider = new ServiceCollection()
            .AddLogging()
            .AddConsoleLogsServices(options => options.SourceId = "test-source")
            .BuildServiceProvider();
        var contextAccessor = serviceProvider.GetRequiredService<IConsoleLogContextAccessor>();
        var provider = serviceProvider.GetRequiredService<IConsoleLogProvider>();

        using (contextAccessor.PushWorkflowInstanceId("workflow-console"))
            await provider.PublishAsync(new ConsoleLogLine { Text = "message", Source = new ConsoleLogSource { Id = "test-source" } });

        var result = await provider.GetRecentAsync(new ConsoleLogFilter
        {
            Metadata = new Dictionary<string, string>
            {
                [ConsoleLogMetadataKeys.WorkflowInstanceId] = "workflow-console"
            }
        });

        var line = Assert.Single(result.Items);
        Assert.Equal("workflow-console", line.Metadata[ConsoleLogMetadataKeys.WorkflowInstanceId]);
    }

    [Fact]
    public async Task ConsoleCapture_AttachesAmbientElsaMetadataAtWriteTime()
    {
        await using var serviceProvider = new ServiceCollection()
            .AddLogging()
            .AddConsoleLogsServices(options => options.SourceId = "test-source")
            .BuildServiceProvider();
        var contextAccessor = serviceProvider.GetRequiredService<IConsoleLogContextAccessor>();
        var initializer = serviceProvider.GetServices<IShellInitializer>().OfType<ConsoleLogCaptureShellInitializer>().Single();

        await initializer.InitializeAsync(CancellationToken.None);

        try
        {
            var line = $"console-workflow-capture-{Guid.NewGuid():N}";
            using (contextAccessor.PushWorkflowInstanceId("workflow-captured"))
                Console.WriteLine(line);

            var provider = serviceProvider.GetRequiredService<IConsoleLogProvider>();

            await AssertEventuallyAsync(async () =>
            {
                var result = await provider.GetRecentAsync(new()
                {
                    Metadata = new Dictionary<string, string>
                    {
                        [ConsoleLogMetadataKeys.WorkflowInstanceId] = "workflow-captured"
                    },
                    Query = line,
                    Limit = 10
                });

                var capturedLine = Assert.Single(result.Items);
                Assert.Equal("workflow-captured", capturedLine.Metadata[ConsoleLogMetadataKeys.WorkflowInstanceId]);
            });
        }
        finally
        {
            var drainHandler = serviceProvider.GetServices<IDrainHandler>().OfType<ConsoleLogCaptureShellDrainHandler>().Single();
            await drainHandler.DrainAsync(new NoopDrainExtensionHandle(), CancellationToken.None);
        }
    }

    [Fact]
    public async Task AddConsoleLogsServices_DecoratesExistingProvider()
    {
        var innerProvider = new RecordingConsoleLogProvider();
        await using var serviceProvider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConsoleLogProvider>(innerProvider)
            .AddConsoleLogsServices()
            .BuildServiceProvider();
        var contextAccessor = serviceProvider.GetRequiredService<IConsoleLogContextAccessor>();
        var provider = serviceProvider.GetRequiredService<IConsoleLogProvider>();

        using (contextAccessor.PushWorkflowInstanceId("workflow-console"))
            await provider.PublishAsync(new ConsoleLogLine { Text = "message", Source = new ConsoleLogSource { Id = "test-source" } });

        Assert.NotNull(innerProvider.PublishedLine);
        Assert.Equal("workflow-console", innerProvider.PublishedLine.Metadata[ConsoleLogMetadataKeys.WorkflowInstanceId]);
    }

    [Fact]
    public async Task DecoratedProvider_FiltersRecentRowsByMetadataWhenInnerProviderDoesNot()
    {
        var innerProvider = new MetadataIgnoringConsoleLogProvider();
        await using var serviceProvider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConsoleLogProvider>(innerProvider)
            .AddConsoleLogsServices()
            .BuildServiceProvider();
        var provider = serviceProvider.GetRequiredService<IConsoleLogProvider>();

        await provider.PublishAsync(CreateLine("workflow-a", "a"));
        await provider.PublishAsync(CreateLine("workflow-b", "b"));

        var result = await provider.GetRecentAsync(new()
        {
            Metadata = new Dictionary<string, string>
            {
                [ConsoleLogMetadataKeys.WorkflowInstanceId] = "workflow-b"
            }
        });

        var line = Assert.Single(result.Items);
        Assert.Equal("b", line.Text);
    }

    [Fact]
    public async Task DecoratedProvider_FiltersRecentRowsByBufferedMetadataWhenInnerProviderDropsMetadata()
    {
        var innerProvider = new MetadataDroppingConsoleLogProvider();
        await using var serviceProvider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConsoleLogProvider>(innerProvider)
            .AddConsoleLogsServices()
            .BuildServiceProvider();
        var contextAccessor = serviceProvider.GetRequiredService<IConsoleLogContextAccessor>();
        var provider = serviceProvider.GetRequiredService<IConsoleLogProvider>();

        using (contextAccessor.PushWorkflowInstanceId("workflow-buffered"))
            await provider.PublishAsync(new ConsoleLogLine { Text = "buffered", Source = new ConsoleLogSource { Id = "test-source" } });

        Assert.Empty(Assert.Single(innerProvider.PublishedLines).Metadata);

        var result = await provider.GetRecentAsync(new()
        {
            Metadata = new Dictionary<string, string>
            {
                [ConsoleLogMetadataKeys.WorkflowInstanceId] = "workflow-buffered"
            }
        });

        var line = Assert.Single(result.Items);
        Assert.Equal("buffered", line.Text);
        Assert.Equal("workflow-buffered", line.Metadata[ConsoleLogMetadataKeys.WorkflowInstanceId]);
    }

    [Fact]
    public async Task DecoratedProvider_FiltersLiveRowsByMetadataWhenInnerProviderDoesNot()
    {
        var innerProvider = new MetadataIgnoringConsoleLogProvider();
        innerProvider.LiveItems.Add(CreateLine("workflow-a", "a"));
        innerProvider.LiveItems.Add(CreateLine("workflow-b", "b"));

        await using var serviceProvider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConsoleLogProvider>(innerProvider)
            .AddConsoleLogsServices()
            .BuildServiceProvider();
        var provider = serviceProvider.GetRequiredService<IConsoleLogProvider>();

        var lines = await provider.SubscribeAsync(new()
        {
            Metadata = new Dictionary<string, string>
            {
                [ConsoleLogMetadataKeys.WorkflowInstanceId] = "workflow-b"
            }
        }).Where(x => x.Line != null).Select(x => x.Line!).ToListAsync();

        var line = Assert.Single(lines);
        Assert.Equal("b", line.Text);
    }

    private static void ApplyUseConsoleLogs(IServiceCollection services)
    {
        var module = services.CreateModule();
        module.UseConsoleLogs();
        module.Apply();
    }

    private static IReadOnlyList<IHostedService> GetCaptureHostedServices(IServiceProvider serviceProvider) =>
        serviceProvider.GetServices<IHostedService>().Where(x => x.GetType() == typeof(ConsoleLogCaptureHostedService)).ToList();

    private static async Task AssertCapturedOnceAsync(IServiceProvider serviceProvider, string line, Func<Task> drainCaptureAsync)
    {
        Console.WriteLine(line);

        var provider = serviceProvider.GetRequiredService<IConsoleLogProvider>();

        try
        {
            await AssertEventuallyAsync(async () =>
            {
                var result = await provider.GetRecentAsync(new()
                {
                    Query = line,
                    Limit = 10
                });

                Assert.Contains(result.Items, x => x.Text.Contains(line, StringComparison.Ordinal));
            });
        }
        finally
        {
            await drainCaptureAsync();
        }

        var finalResult = await provider.GetRecentAsync(new()
        {
            Query = line,
            Limit = 10
        });

        Assert.Single(finalResult.Items, x => x.Text.Contains(line, StringComparison.Ordinal));
    }

    private static void AssertConsoleLogPipelineContributors(IServiceProvider serviceProvider)
    {
        Assert.Contains(serviceProvider.GetServices<IWorkflowExecutionPipelineContributor>(), x => x.GetType() == typeof(ConsoleLogWorkflowExecutionPipelineContributor));
        Assert.Contains(serviceProvider.GetServices<IActivityExecutionPipelineContributor>(), x => x.GetType() == typeof(ConsoleLogActivityExecutionPipelineContributor));
    }

    private static async Task AssertEventuallyAsync(Func<Task> assertion)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
        Exception? lastException = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                await assertion();
                return;
            }
            catch (Xunit.Sdk.XunitException e)
            {
                lastException = e;
                await Task.Delay(25);
            }
        }

        if (lastException != null)
            throw lastException;
    }

    private static ConsoleLogLine CreateLine(string workflowInstanceId, string text) => new()
    {
        Text = text,
        Source = new ConsoleLogSource { Id = "test-source" },
        Metadata = new Dictionary<string, string>
        {
            [ConsoleLogMetadataKeys.WorkflowInstanceId] = workflowInstanceId
        }
    };

    private sealed class RecordingConsoleLogProvider : IConsoleLogProvider
    {
        public ConsoleLogLine? PublishedLine { get; private set; }

        public ValueTask PublishAsync(ConsoleLogLine line, CancellationToken cancellationToken = default)
        {
            PublishedLine = line;
            return ValueTask.CompletedTask;
        }

        public ValueTask<RecentConsoleLogsResult> GetRecentAsync(ConsoleLogFilter filter, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(new RecentConsoleLogsResult());
        }

        public IAsyncEnumerable<ConsoleLogStreamingItem> SubscribeAsync(ConsoleLogFilter filter, CancellationToken cancellationToken = default)
        {
            return AsyncEnumerable.Empty<ConsoleLogStreamingItem>();
        }

        public ValueTask<IReadOnlyCollection<ConsoleLogSource>> ListSourcesAsync(CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult<IReadOnlyCollection<ConsoleLogSource>>([]);
        }
    }

    private sealed class MetadataIgnoringConsoleLogProvider : IConsoleLogProvider
    {
        public List<ConsoleLogLine> RecentItems { get; } = [];
        public List<ConsoleLogLine> LiveItems { get; } = [];

        public ValueTask PublishAsync(ConsoleLogLine line, CancellationToken cancellationToken = default)
        {
            RecentItems.Add(line);
            return ValueTask.CompletedTask;
        }

        public ValueTask<RecentConsoleLogsResult> GetRecentAsync(ConsoleLogFilter filter, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(new RecentConsoleLogsResult { Items = RecentItems });
        }

        public async IAsyncEnumerable<ConsoleLogStreamingItem> SubscribeAsync(
            ConsoleLogFilter filter,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var line in LiveItems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return ConsoleLogStreamingItem.FromLine(line);
                await Task.Yield();
            }
        }

        public ValueTask<IReadOnlyCollection<ConsoleLogSource>> ListSourcesAsync(CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult<IReadOnlyCollection<ConsoleLogSource>>([]);
        }
    }

    private sealed class MetadataDroppingConsoleLogProvider : IConsoleLogProvider
    {
        public List<ConsoleLogLine> PublishedLines { get; } = [];

        public ValueTask PublishAsync(ConsoleLogLine line, CancellationToken cancellationToken = default)
        {
            PublishedLines.Add(line with { Metadata = new Dictionary<string, string>() });
            return ValueTask.CompletedTask;
        }

        public ValueTask<RecentConsoleLogsResult> GetRecentAsync(ConsoleLogFilter filter, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(new RecentConsoleLogsResult { Items = PublishedLines });
        }

        public IAsyncEnumerable<ConsoleLogStreamingItem> SubscribeAsync(ConsoleLogFilter filter, CancellationToken cancellationToken = default)
        {
            return AsyncEnumerable.Empty<ConsoleLogStreamingItem>();
        }

        public ValueTask<IReadOnlyCollection<ConsoleLogSource>> ListSourcesAsync(CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult<IReadOnlyCollection<ConsoleLogSource>>([]);
        }
    }

    private sealed class NoopDrainExtensionHandle : IDrainExtensionHandle
    {
        public bool TryExtend(TimeSpan requestedExtension, out TimeSpan grantedExtension)
        {
            grantedExtension = TimeSpan.Zero;
            return false;
        }
    }
}
