using CShells;
using CShells.Configuration;
using Elsa.Extensions;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.AzureServiceBus.Options;
using Elsa.ServiceBus.Rebus.AzureServiceBus.ShellFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Rebus.Activation;
using Rebus.Config;

namespace Elsa.ServiceBus.Rebus.UnitTests.AzureServiceBus;

public class RebusAzureServiceBusFeatureTests
{
    [Fact]
    public void UseAzureServiceBus_SetsTheTransportConfiguration()
    {
        var options = new RebusOptions();

        var returned = options.UseAzureServiceBus("Endpoint=sb://example.servicebus.windows.net/;SharedAccessKeyName=key;SharedAccessKey=secret");

        Assert.Same(options, returned);
        Assert.NotNull(options.ConfigureTransport);
        Assert.NotNull(options.ConfigureBroadcastTransport);
    }

    [Fact]
    public void UseAzureServiceBus_WithoutConnectionString_FailsWhenTheTransportIsConfigured()
    {
        var options = new RebusOptions().UseAzureServiceBus(new RebusAzureServiceBusOptions());
        using var activator = new BuiltinHandlerActivator();

        var exception = Assert.Throws<InvalidOperationException>(() => Configure.With(activator)
            .Transport(t => options.ConfigureTransport!(t, "work")));

        Assert.Contains(nameof(RebusAzureServiceBusOptions.ConnectionString), exception.Message);
    }

    [Fact]
    public void UseAzureServiceBus_WithoutConnectionString_FailsWhenTheBroadcastTransportIsConfigured()
    {
        var options = new RebusOptions().UseAzureServiceBus(new RebusAzureServiceBusOptions());
        using var activator = new BuiltinHandlerActivator();

        var exception = Assert.Throws<InvalidOperationException>(() => Configure.With(activator)
            .Transport(t => options.ConfigureBroadcastTransport!(t, "broadcast")));

        Assert.Contains(nameof(RebusAzureServiceBusOptions.ConnectionString), exception.Message);
    }

    [Fact]
    public void Feature_BindsTheConnectionStringFromShellConfiguration()
    {
        var provider = BuildProvider(new Dictionary<string, string?> { ["RebusAzureServiceBus:ConnectionString"] = "Endpoint=sb://broker.servicebus.windows.net/;SharedAccessKeyName=key;SharedAccessKey=secret" });

        var azureServiceBus = provider.GetRequiredService<IOptions<RebusAzureServiceBusOptions>>().Value;

        Assert.Equal("Endpoint=sb://broker.servicebus.windows.net/;SharedAccessKeyName=key;SharedAccessKey=secret", azureServiceBus.ConnectionString);
    }

    [Fact]
    public void Feature_ConfiguresTheRebusTransport()
    {
        var provider = BuildProvider(new Dictionary<string, string?> { ["RebusAzureServiceBus:ConnectionString"] = "Endpoint=sb://broker.servicebus.windows.net/;SharedAccessKeyName=key;SharedAccessKey=secret" });

        var rebus = provider.GetRequiredService<IOptions<RebusOptions>>().Value;

        Assert.NotNull(rebus.ConfigureTransport);
        Assert.NotNull(rebus.ConfigureBroadcastTransport);
    }

    [Fact]
    public void Feature_WithoutConnectionString_FailsOptionsValidation()
    {
        var provider = BuildProvider(new Dictionary<string, string?>());

        var exception = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<RebusAzureServiceBusOptions>>().Value);

        Assert.Contains(nameof(RebusAzureServiceBusOptions.ConnectionString), exception.Message);
    }

    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddSingleton(new ShellConfiguration(new ShellSettings { Id = "shell-a" }, configuration));
        new RebusAzureServiceBusFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }
}
