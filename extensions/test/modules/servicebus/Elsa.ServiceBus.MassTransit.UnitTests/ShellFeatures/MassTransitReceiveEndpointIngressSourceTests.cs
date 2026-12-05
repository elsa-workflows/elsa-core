using CShells;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.ServiceBus.MassTransit.ShellFeatures;
using Elsa.ServiceBus.MassTransit.ShellFeatures.Handlers;
using Elsa.ServiceBus.MassTransit.ShellFeatures.IngressSources;
using Elsa.Workflows.Runtime;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Elsa.ServiceBus.MassTransit.UnitTests.ShellFeatures;

public class MassTransitReceiveEndpointIngressSourceTests
{
    [Fact]
    public void FeatureRegistersIngressSourceAndReceiveEndpointObserver()
    {
        var services = new ServiceCollection();

        new MassTransitFeature(new ShellFeatureContext(new ShellSettings(), [])).ConfigureServices(services);

        Assert.Contains(services, x => x.ServiceType == typeof(MassTransitReceiveEndpointIngressSource) && x.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, x => x.ServiceType == typeof(IIngressSource) && x.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, x => x.ServiceType == typeof(IReceiveEndpointObserver) && x.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, x => x.ImplementationType == typeof(MassTransitReceiveEndpointAdminPauseHandler));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IDrainHandler) && x.ImplementationType == typeof(MassTransitReceiveEndpointIngressSource));
    }

    [Fact]
    public async Task PauseAsync_StopsReceiveEndpoints_AndDoesNotStopTheBus()
    {
        var endpoint = Substitute.For<IReceiveEndpoint>();
        var source = new MassTransitReceiveEndpointIngressSource(new TestLogger());

        await source.Ready(CreateReady(endpoint));
        await source.PauseAsync(CancellationToken.None);

        await endpoint.Received(1).Stop(Arg.Any<CancellationToken>());
        Assert.Equal(IngressSourceState.Paused, source.CurrentState);
    }

    [Fact]
    public async Task PauseAsync_LogsFailuresAndDoesNotThrow()
    {
        var endpoint = Substitute.For<IReceiveEndpoint>();
        endpoint.InputAddress.Returns(new Uri("queue:test"));
        endpoint.Stop(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("endpoint stop failed"));

        var logger = new TestLogger();
        var source = new MassTransitReceiveEndpointIngressSource(logger);

        await source.Ready(CreateReady(endpoint));

        var exception = await Record.ExceptionAsync(async () => await source.PauseAsync(CancellationToken.None));

        Assert.Null(exception);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
        Assert.Equal(IngressSourceState.PauseFailed, source.CurrentState);
    }

    [Fact]
    public async Task Ready_WhilePaused_StopsTheNewEndpoint()
    {
        var first = Substitute.For<IReceiveEndpoint>();
        var late = Substitute.For<IReceiveEndpoint>();
        late.InputAddress.Returns(new Uri("queue:late"));
        var source = new MassTransitReceiveEndpointIngressSource(new TestLogger());

        await source.Ready(CreateReady(first));
        await source.PauseAsync(CancellationToken.None);
        await first.Received(1).Stop(Arg.Any<CancellationToken>());

        await source.Ready(CreateReady(late));

        await late.Received(1).Stop(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PauseAsync_AfterBusStart_StopsConsumptionUntilResume()
    {
        var received = new TaskCompletionSource<Ping>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(received);
        services.AddSingleton<MassTransitReceiveEndpointIngressSource>();
        services.AddSingleton<IIngressSource>(sp => sp.GetRequiredService<MassTransitReceiveEndpointIngressSource>());
        services.AddReceiveEndpointObserver(sp => sp.GetRequiredService<MassTransitReceiveEndpointIngressSource>());
        services.AddMassTransit(x =>
        {
            x.AddConsumer<PingConsumer>();
            x.UsingInMemory((context, cfg) => cfg.ConfigureEndpoints(context));
        });

        await using var provider = services.BuildServiceProvider();
        var bus = provider.GetRequiredService<IBusControl>();
        var source = provider.GetRequiredService<MassTransitReceiveEndpointIngressSource>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await bus.StartAsync(timeout.Token);
        try
        {
            await source.PauseAsync(timeout.Token);
            Assert.Equal(IngressSourceState.Paused, source.CurrentState);

            await bus.Publish(new Ping("during-pause"), timeout.Token);

            var paused = await Record.ExceptionAsync(() => received.Task.WaitAsync(TimeSpan.FromSeconds(1), timeout.Token));
            Assert.IsType<TimeoutException>(paused);
            Assert.False(received.Task.IsCompleted);

            await source.ResumeAsync(timeout.Token);
            Assert.Equal(IngressSourceState.Running, source.CurrentState);

            // In-memory may redeliver the paused message on resume, or drop it; publish again so
            // consumption is observed either way.
            if (!received.Task.IsCompleted)
                await bus.Publish(new Ping("after-resume"), timeout.Token);

            var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token);
            Assert.False(string.IsNullOrEmpty(message.Label));
        }
        finally
        {
            await bus.StopAsync(CancellationToken.None);
        }
    }

    public record Ping(string Label);

    private sealed class PingConsumer(TaskCompletionSource<Ping> received) : IConsumer<Ping>
    {
        public Task Consume(ConsumeContext<Ping> context)
        {
            received.TrySetResult(context.Message);
            return Task.CompletedTask;
        }
    }

    private static ReceiveEndpointReady CreateReady(IReceiveEndpoint endpoint)
    {
        var ready = Substitute.For<ReceiveEndpointReady>();
        ready.ReceiveEndpoint.Returns(endpoint);
        ready.InputAddress.Returns(endpoint.InputAddress ?? new Uri("queue:test"));
        ready.IsStarted.Returns(true);
        return ready;
    }

    private sealed class TestLogger : ILogger<MassTransitReceiveEndpointIngressSource>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, exception, formatter(state, exception)));
    }
}
