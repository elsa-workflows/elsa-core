using Elsa.Nats.Utilities;

namespace Elsa.Nats.UnitTests.Utilities;

public class NatsSubjectsTests
{
    [Theory]
    // Exact
    [InlineData("orders.new", "orders.new", true)]
    [InlineData("orders.new", "orders.cancelled", false)]
    [InlineData("orders.new", "orders", false)]
    [InlineData("orders", "orders.new", false)]
    // Single-token wildcard
    [InlineData("orders.*", "orders.new", true)]
    [InlineData("orders.*", "orders.new.priority", false)]
    [InlineData("orders.*", "orders", false)]
    [InlineData("orders.*.status", "orders.42.status", true)]
    [InlineData("*", "single", true)]
    [InlineData("*", "two.tokens", false)]
    // Multi-token wildcard (matches one or more tokens, verified against a real NATS server)
    [InlineData("orders.>", "orders.new", true)]
    [InlineData("orders.>", "orders.new.priority", true)]
    [InlineData("orders.>", "orders", false)]
    [InlineData("orders.new.>", "orders.new", false)]
    [InlineData(">", "anything.at.all", true)]
    [InlineData(">", "single", true)]
    // Invalid shapes never match
    [InlineData("", "orders.new", false)]
    [InlineData("orders.new", "", false)]
    [InlineData("orders..new", "orders.new", false)]
    [InlineData(".orders", ".orders", false)]
    public void IsMatch_ReturnsExpectedResult(string pattern, string subject, bool expected)
    {
        Assert.Equal(expected, NatsSubjects.IsMatch(pattern, subject));
    }

    [Theory]
    [InlineData("orders.new", true)]
    [InlineData("orders", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("orders.*", false)]
    [InlineData("orders.>", false)]
    [InlineData("orders..new", false)]
    [InlineData(".orders", false)]
    [InlineData("orders.", false)]
    [InlineData("orders new", false)]
    public void IsValidPublishSubject_ReturnsExpectedResult(string subject, bool expected)
    {
        Assert.Equal(expected, NatsSubjects.IsValidPublishSubject(subject));
    }

    [Theory]
    [InlineData("orders.new", true)]
    [InlineData("orders.*", true)]
    [InlineData("orders.>", true)]
    [InlineData(">", true)]
    [InlineData("*", true)]
    [InlineData("orders.*.status", true)]
    [InlineData("", false)]
    [InlineData("orders.>.status", false)]
    [InlineData("orders..new", false)]
    [InlineData("orders.new*", false)]
    [InlineData("orders.>new", false)]
    [InlineData("orders new", false)]
    public void IsValidPattern_ReturnsExpectedResult(string pattern, bool expected)
    {
        Assert.Equal(expected, NatsSubjects.IsValidPattern(pattern));
    }
}
