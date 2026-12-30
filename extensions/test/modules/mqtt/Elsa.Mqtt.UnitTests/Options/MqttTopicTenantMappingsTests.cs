using Elsa.Mqtt.Options;
using Microsoft.Extensions.Configuration;

namespace Elsa.Mqtt.UnitTests.Options;

public class MqttTopicTenantMappingsTests
{
    [Fact]
    public void TopicTenantMappings_BindFromConfiguration_AndAreCaseSensitive()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TopicTenantMappings:Sensors/Temp"] = "tenant-a"
            })
            .Build();

        var options = new MqttOptions();
        configuration.Bind(options);

        Assert.Equal("tenant-a", options.TopicTenantMappings["Sensors/Temp"]);
        Assert.False(options.TopicTenantMappings.ContainsKey("sensors/temp"));
    }
}
