using Elsa.Nats.Options;
using Elsa.Nats.Services;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Elsa.Nats.UnitTests.Services;

public class NatsConnectionFactoryTests
{
    // ---------- ResolveConnection ----------

    [Fact]
    public void ResolveConnection_ThrowsInvalidOperationException_WhenConnectionNotFound()
    {
        var options = new NatsOptions();
        var factory = new NatsConnectionFactory(MsOptions.Create(options));

        Assert.Throws<InvalidOperationException>(() => factory.ResolveConnection("non-existent"));
    }

    [Fact]
    public void ResolveConnection_UsesDefaultConnectionName_WhenNameIsNull()
    {
        var options = new NatsOptions().AddDefaultConnection(new NatsConnectionOptions { Url = "nats://localhost:4222" });
        var factory = new NatsConnectionFactory(MsOptions.Create(options));

        var result = factory.ResolveConnection(null);

        Assert.NotNull(result);
        Assert.Equal("nats://localhost:4222", result.Url);
    }

    [Fact]
    public void ResolveConnection_ReturnsOptions_ForNamedConnection()
    {
        var options = new NatsOptions().AddConnection("remote", new NatsConnectionOptions { Url = "nats://broker.example.com:4222" });
        var factory = new NatsConnectionFactory(MsOptions.Create(options));

        var result = factory.ResolveConnection("remote");

        Assert.Equal("nats://broker.example.com:4222", result.Url);
    }

    [Fact]
    public void ResolveConnection_IsCaseInsensitive()
    {
        var options = new NatsOptions().AddConnection("MyBroker", new NatsConnectionOptions());
        var factory = new NatsConnectionFactory(MsOptions.Create(options));

        Assert.NotNull(factory.ResolveConnection("mybroker"));
        Assert.NotNull(factory.ResolveConnection("MYBROKER"));
        Assert.NotNull(factory.ResolveConnection("MyBroker"));
    }

    [Fact]
    public void ResolveConnection_ErrorMessage_ContainsConnectionName()
    {
        var options = new NatsOptions();
        var factory = new NatsConnectionFactory(MsOptions.Create(options));

        var ex = Assert.Throws<InvalidOperationException>(() => factory.ResolveConnection("missing-server"));

        Assert.Contains("missing-server", ex.Message);
    }
}
