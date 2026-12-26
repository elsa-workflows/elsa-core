using System.Text;
using Elsa.Nats.Models;
using NATS.Client.Core;
using NSubstitute;

namespace Elsa.Nats.UnitTests.Utilities;

public class NatsMsgExtensionsTests
{
    [Fact]
    public void ToNatsMessage_DecodesPayloadAndHeaders()
    {
        var connection = Substitute.For<INatsConnection>();
        var headers = new NatsHeaders { ["correlation-id"] = "42", ["traceparent"] = "abc" };
        var data = Encoding.UTF8.GetBytes("hello");
        var message = new NatsMsg<byte[]>("orders.new", "_INBOX.1", data.Length, headers, data, connection, default);

        var result = message.ToNatsMessage();

        Assert.Equal("orders.new", result.Subject);
        Assert.Equal("hello", result.Message);
        Assert.Equal("_INBOX.1", result.ReplyTo);
        Assert.Equal("42", result.Headers["correlation-id"]);
        Assert.Equal("abc", result.Headers["traceparent"]);
    }

    [Fact]
    public void ToNatsMessage_EmptyPayload_BecomesEmptyString()
    {
        var connection = Substitute.For<INatsConnection>();
        var message = new NatsMsg<byte[]>("orders.new", null, 0, new NatsHeaders(), [], connection, default);

        var result = message.ToNatsMessage();

        Assert.Equal(string.Empty, result.Message);
        Assert.Empty(result.Headers);
    }

    [Fact]
    public void ToNatsHeaders_ConvertsValuesToStrings()
    {
        var headers = NatsMsgExtensions.ToNatsHeaders(new Dictionary<string, object>
        {
            ["name"] = "elasa",
            ["count"] = 3,
        });

        Assert.NotNull(headers);
        Assert.True(headers!.TryGetLastValue("name", out var name));
        Assert.Equal("elasa", name);
        Assert.True(headers.TryGetLastValue("count", out var count));
        Assert.Equal("3", count);
    }

    [Fact]
    public void ToNatsHeaders_NullOrEmpty_ReturnsNull()
    {
        Assert.Null(NatsMsgExtensions.ToNatsHeaders(null));
        Assert.Null(NatsMsgExtensions.ToNatsHeaders(new Dictionary<string, object>()));
    }
}
