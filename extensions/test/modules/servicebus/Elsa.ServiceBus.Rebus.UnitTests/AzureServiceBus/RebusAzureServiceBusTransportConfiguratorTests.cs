using System.Reflection;
using Elsa.ServiceBus.Rebus.AzureServiceBus.Configurators;
using Elsa.ServiceBus.Rebus.AzureServiceBus.Options;
using Rebus.Activation;
using Rebus.Config;

namespace Elsa.ServiceBus.Rebus.UnitTests.AzureServiceBus;

public class RebusAzureServiceBusTransportConfiguratorTests
{
    private const string ConnectionString = "Endpoint=sb://example.servicebus.windows.net/;SharedAccessKeyName=key;SharedAccessKey=secret";

    [Fact]
    public void Configure_RegistersTheTransportWithoutConnecting()
    {
        var options = new RebusAzureServiceBusOptions { ConnectionString = ConnectionString };
        using var activator = new BuiltinHandlerActivator();

        var exception = Record.Exception(() => Configure.With(activator)
            .Transport(t => RebusAzureServiceBusTransportConfigurator.Configure(t, "shared.shell-a.work", options)));

        Assert.Null(exception);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Configure_WithoutConnectionString_ThrowsWithAClearMessage(string? connectionString)
    {
        var options = new RebusAzureServiceBusOptions { ConnectionString = connectionString };
        using var activator = new BuiltinHandlerActivator();

        var exception = Assert.Throws<InvalidOperationException>(() => Configure.With(activator)
            .Transport(t => RebusAzureServiceBusTransportConfigurator.Configure(t, "work", options)));

        Assert.Contains(nameof(RebusAzureServiceBusOptions.ConnectionString), exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Configure_WithoutInputQueueName_Throws(string? inputQueueName)
    {
        var options = new RebusAzureServiceBusOptions { ConnectionString = ConnectionString };
        using var activator = new BuiltinHandlerActivator();

        Assert.ThrowsAny<ArgumentException>(() => Configure.With(activator)
            .Transport(t => RebusAzureServiceBusTransportConfigurator.Configure(t, inputQueueName!, options)));
    }

    [Fact]
    public void Configure_DoesNotEnablePrefetching()
    {
        // Prefetched messages sit under peek locks that expire while the work bus is paused for a drain, which raises their delivery
        // count and can dead-letter them. Prefetching is off by default in Rebus.AzureServiceBus (AzureServiceBusTransportSettings,
        // EnablePrefetching, 10.6.0), so the configurator must simply never call EnablePrefetching.
        var settings = ConfigureWork();

        Assert.False(ReadSetting<bool>(settings, "PrefetchingEnabled"));
    }

    [Fact]
    public void ConfigureBroadcast_DoesNotEnablePrefetching()
    {
        var settings = ConfigureBroadcastQueue();

        Assert.False(ReadSetting<bool>(settings, "PrefetchingEnabled"));
    }

    [Fact]
    public void Configure_RenewsPeekLocksAndUsesTheNativeDeliveryCount()
    {
        var settings = ConfigureWork();

        Assert.True(ReadSetting<bool>(settings, "AutomaticPeekLockRenewalEnabled"));
        Assert.True(ReadSetting<bool>(settings, "NativeMessageDeliveryCountEnabled"));
    }

    [Fact]
    public void Configure_DoesNotDeleteTheWorkQueueWhenIdle()
    {
        var settings = ConfigureWork();

        Assert.Null(ReadSetting<TimeSpan?>(settings, "AutoDeleteOnIdle"));
    }

    [Fact]
    public void ConfigureBroadcast_RegistersTheTransportWithoutConnecting()
    {
        var options = new RebusAzureServiceBusOptions { ConnectionString = ConnectionString };
        using var activator = new BuiltinHandlerActivator();

        var exception = Record.Exception(() => Configure.With(activator)
            .Transport(t => RebusAzureServiceBusTransportConfigurator.ConfigureBroadcast(t, "shared.shell-a.broadcast.instance", options)));

        Assert.Null(exception);
    }

    [Fact]
    public void ConfigureBroadcast_DeletesTheQueueWhenIdle()
    {
        var settings = ConfigureBroadcastQueue();

        Assert.Equal(RebusAzureServiceBusTransportConfigurator.BroadcastQueueIdleTimeout, ReadSetting<TimeSpan?>(settings, "AutoDeleteOnIdle"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ConfigureBroadcast_WithoutBroadcastQueueName_Throws(string? broadcastQueueName)
    {
        var options = new RebusAzureServiceBusOptions { ConnectionString = ConnectionString };
        using var activator = new BuiltinHandlerActivator();

        Assert.ThrowsAny<ArgumentException>(() => Configure.With(activator)
            .Transport(t => RebusAzureServiceBusTransportConfigurator.ConfigureBroadcast(t, broadcastQueueName!, options)));
    }

    [Fact]
    public void ConfigureBroadcast_WithoutConnectionString_ThrowsWithAClearMessage()
    {
        var options = new RebusAzureServiceBusOptions();
        using var activator = new BuiltinHandlerActivator();

        var exception = Assert.Throws<InvalidOperationException>(() => Configure.With(activator)
            .Transport(t => RebusAzureServiceBusTransportConfigurator.ConfigureBroadcast(t, "broadcast", options)));

        Assert.Contains(nameof(RebusAzureServiceBusOptions.ConnectionString), exception.Message);
    }

    private static AzureServiceBusTransportSettings ConfigureWork()
    {
        var options = new RebusAzureServiceBusOptions { ConnectionString = ConnectionString };
        using var activator = new BuiltinHandlerActivator();
        AzureServiceBusTransportSettings? settings = null;

        Configure.With(activator).Transport(t => settings = RebusAzureServiceBusTransportConfigurator.Configure(t, "shared.shell-a.work", options));

        return settings!;
    }

    private static AzureServiceBusTransportSettings ConfigureBroadcastQueue()
    {
        var options = new RebusAzureServiceBusOptions { ConnectionString = ConnectionString };
        using var activator = new BuiltinHandlerActivator();
        AzureServiceBusTransportSettings? settings = null;

        Configure.With(activator).Transport(t => settings = RebusAzureServiceBusTransportConfigurator.ConfigureBroadcast(t, "shared.shell-a.broadcast.instance", options));

        return settings!;
    }

    /// <summary>
    /// Rebus.AzureServiceBus exposes no way to read its settings back, so the tests read the internal properties. If a package
    /// update renames one, this fails here instead of silently asserting nothing.
    /// </summary>
    private static T ReadSetting<T>(AzureServiceBusTransportSettings settings, string name)
    {
        var property = typeof(AzureServiceBusTransportSettings).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.True(property != null, $"Rebus.AzureServiceBus no longer has a setting named {name}. Update this test to the new name.");
        return (T)property.GetValue(settings)!;
    }
}
