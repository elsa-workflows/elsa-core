using Elsa.ServiceBus.Rebus.AzureServiceBus.Configurators;
using Rebus.AzureServiceBus.NameFormat;

namespace Elsa.ServiceBus.Rebus.UnitTests.AzureServiceBus;

public class ShortSubscriptionNameFormatterTests
{
    private readonly ShortSubscriptionNameFormatter _formatter = new(new DefaultNameFormatter());

    [Fact]
    public void FormatSubscriptionName_ShortName_IsUnchanged()
    {
        Assert.Equal("shared.shell-a.work", _formatter.FormatSubscriptionName("shared.shell-a.work"));
    }

    [Fact]
    public void FormatSubscriptionName_NameAtTheLimit_IsUnchanged()
    {
        var name = new string('a', ShortSubscriptionNameFormatter.MaxSubscriptionNameLength);

        Assert.Equal(name, _formatter.FormatSubscriptionName(name));
    }

    [Fact]
    public void FormatSubscriptionName_LongName_FitsTheLimitAndStaysReadable()
    {
        var name = "shared.shell-a.broadcast." + Guid.NewGuid().ToString("N");

        var formatted = _formatter.FormatSubscriptionName(name);

        Assert.Equal(ShortSubscriptionNameFormatter.MaxSubscriptionNameLength, formatted.Length);
        Assert.StartsWith("shared.shell-a", formatted);
    }

    [Fact]
    public void FormatSubscriptionName_LongName_IsStable()
    {
        var name = "shared.shell-a.broadcast." + Guid.NewGuid().ToString("N");

        Assert.Equal(_formatter.FormatSubscriptionName(name), _formatter.FormatSubscriptionName(name));
    }

    [Fact]
    public void FormatSubscriptionName_InstancesThatOnlyDifferAtTheEnd_GetDifferentNames()
    {
        var first = _formatter.FormatSubscriptionName("shared.shell-a.broadcast." + new string('a', 32));
        var second = _formatter.FormatSubscriptionName("shared.shell-a.broadcast." + new string('a', 31) + "b");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void FormatQueueNameAndTopicName_AreNotShortened()
    {
        var name = "shared.shell-a.broadcast." + new string('a', 60);
        var inner = new DefaultNameFormatter();

        Assert.Equal(inner.FormatQueueName(name), _formatter.FormatQueueName(name));
        Assert.Equal(inner.FormatTopicName(name), _formatter.FormatTopicName(name));
    }
}
