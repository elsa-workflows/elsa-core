using System.Reflection;
using CShells;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.ServiceBus.MassTransit.ShellFeatures;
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
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IDrainHandler) && x.ImplementationType == typeof(MassTransitReceiveEndpointIngressSource));
    }

    [Fact]
    public async Task PauseAsync_StopsReceiveEndpoints_AndDoesNotStopTheBus()
    {
        // The source has no IBus / IBusControl dependency, so PauseAsync cannot stop the bus.
        var ctorParameters = typeof(MassTransitReceiveEndpointIngressSource)
            .GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType);
        Assert.DoesNotContain(ctorParameters, t => typeof(IBus).IsAssignableFrom(t));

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
