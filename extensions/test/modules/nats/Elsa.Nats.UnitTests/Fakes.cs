using System.Text;
using System.Threading.Channels;
using Elsa.Nats.Contracts;
using NATS.Client.Core;
using NSubstitute;

namespace Elsa.Nats.UnitTests;

// Fake for the internal INatsConnectionFactory interface (InternalsVisibleTo grants access).
internal sealed class FakeNatsConnectionFactory(INatsConnection connection) : INatsConnectionFactory
{
    public Task<INatsConnection> CreateConnectionAsync(string? connectionName = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(connection);
}

internal static class FakeNatsConnection
{
    /// <summary>Creates a mock connection whose subscriptions are backed by in-memory channels.</summary>
    public static INatsConnection Create(List<(string Subject, string? QueueGroup)>? subscriptions = null)
    {
        var connection = Substitute.For<INatsConnection>();

        connection
            .SubscribeCoreAsync<byte[]>(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<INatsDeserialize<byte[]>>(), Arg.Any<NatsSubOpts?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var subject = ci.ArgAt<string>(0);
                var queueGroup = ci.ArgAt<string?>(1);
                subscriptions?.Add((subject, queueGroup));
                return new ValueTask<INatsSub<byte[]>>(CreateSubscription(subject));
            });

        return connection;
    }

    public static INatsSub<byte[]> CreateSubscription(string subject, Channel<NatsMsg<byte[]>>? channel = null)
    {
        channel ??= Channel.CreateUnbounded<NatsMsg<byte[]>>();
        var subscription = Substitute.For<INatsSub<byte[]>>();
        subscription.Subject.Returns(subject);
        subscription.QueueGroup.Returns((string?)null);
        subscription.Msgs.Returns(channel.Reader);
        subscription.UnsubscribeAsync().Returns(new ValueTask());
        subscription.DisposeAsync().Returns(new ValueTask());
        return subscription;
    }

    public static NatsMsg<byte[]> CreateMessage(
        INatsConnection connection,
        string subject,
        string payload,
        string? replyTo = null,
        NatsHeaders? headers = null)
    {
        var data = Encoding.UTF8.GetBytes(payload);
        return new NatsMsg<byte[]>(subject, replyTo, data.Length, headers ?? new NatsHeaders(), data, connection, default);
    }
}
