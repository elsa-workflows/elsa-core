using CShells;
using CShells.Configuration;
using Elsa.Extensions;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.RabbitMq.Options;
using Elsa.ServiceBus.Rebus.RabbitMq.ShellFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Rebus.Activation;
using Rebus.Config;

namespace Elsa.ServiceBus.Rebus.UnitTests.RabbitMq;

public class RebusRabbitMqFeatureTests
{
    [Fact]
    public void UseRabbitMq_SetsTheTransportConfiguration()
    {
        var options = new RebusOptions();

        var returned = options.UseRabbitMq("amqp://guest:guest@localhost:5672/");

        Assert.Same(options, returned);
        Assert.NotNull(options.ConfigureTransport);
        Assert.NotNull(options.ConfigureBroadcastTransport);
    }

    [Fact]
    public void UseRabbitMq_WithoutConnectionString_FailsWhenTheTransportIsConfigured()
    {
        var options = new RebusOptions().UseRabbitMq(new RebusRabbitMqOptions());
        using var activator = new BuiltinHandlerActivator();

        var exception = Assert.Throws<InvalidOperationException>(() => Configure.With(activator)
            .Transport(t => options.ConfigureTransport!(t, "work")));

        Assert.Contains(nameof(RebusRabbitMqOptions.ConnectionString), exception.Message);
    }

    [Fact]
    public void UseRabbitMq_WithoutConnectionString_FailsWhenTheBroadcastTransportIsConfigured()
    {
        var options = new RebusOptions().UseRabbitMq(new RebusRabbitMqOptions());
        using var activator = new BuiltinHandlerActivator();

        var exception = Assert.Throws<InvalidOperationException>(() => Configure.With(activator)
            .Transport(t => options.ConfigureBroadcastTransport!(t, "broadcast")));

        Assert.Contains(nameof(RebusRabbitMqOptions.ConnectionString), exception.Message);
    }

    [Fact]
    public void Feature_BindsTheConnectionStringFromShellConfiguration()
    {
        var provider = BuildProvider(new Dictionary<string, string?> { ["RebusRabbitMq:ConnectionString"] = "amqp://guest:guest@broker:5672/" });

        var rabbitMq = provider.GetRequiredService<IOptions<RebusRabbitMqOptions>>().Value;

        Assert.Equal("amqp://guest:guest@broker:5672/", rabbitMq.ConnectionString);
    }

    [Fact]
    public void Feature_ConfiguresTheRebusTransport()
    {
        var provider = BuildProvider(new Dictionary<string, string?> { ["RebusRabbitMq:ConnectionString"] = "amqp://guest:guest@broker:5672/" });

        var rebus = provider.GetRequiredService<IOptions<RebusOptions>>().Value;

        Assert.NotNull(rebus.ConfigureTransport);
        Assert.NotNull(rebus.ConfigureBroadcastTransport);
    }

    [Fact]
    public void Feature_WithoutConnectionString_FailsOptionsValidation()
    {
        var provider = BuildProvider(new Dictionary<string, string?>());

        var exception = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<RebusRabbitMqOptions>>().Value);

        Assert.Contains(nameof(RebusRabbitMqOptions.ConnectionString), exception.Message);
    }

    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddSingleton(new ShellConfiguration(new ShellSettings { Id = "shell-a" }, configuration));
        new RebusRabbitMqFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }
}
