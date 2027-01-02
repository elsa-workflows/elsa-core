using System.Text;
using Elsa.Extensions;
using Elsa.Nats.Activities;
using Elsa.Nats.Contracts;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;
using NSubstitute;

namespace Elsa.Nats.UnitTests.Activities;

public class RequestNatsMessageTests
{
    // ---------- Precondition failures ----------

    [Theory]
    [InlineData("")]
    [InlineData("orders.*")]
    [InlineData("orders..new")]
    public async Task ExecuteAsync_CompletesWithFailureOutcome_WhenSubjectIsInvalid(string subject)
    {
        var connection = Substitute.For<INatsConnection>();

        var activity = new RequestNatsMessage
        {
            Subject = new(subject),
            Message = new("ping"),
        };
        var fixture = new ActivityTestFixture(activity);
        fixture.Services.AddScoped<INatsConnectionFactory>(_ => new FakeNatsConnectionFactory(connection));

        var context = await fixture.ExecuteAsync();

        Assert.Equal(ActivityStatus.Completed, context.Status);
        Assert.Null(context.GetResult(activity));
        Assert.True(context.HasOutcome("Failure"));
        await connection.DidNotReceive().RequestAsync<byte[], byte[]>(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<NatsHeaders?>(), Arg.Any<INatsSerialize<byte[]>?>(), Arg.Any<INatsDeserialize<byte[]>?>(), Arg.Any<NatsPubOpts?>(), Arg.Any<NatsSubOpts?>(), Arg.Any<CancellationToken>());
    }

    // ---------- Successful request/reply ----------

    [Fact]
    public async Task ExecuteAsync_CompletesWithSuccessOutcome_AndExposesReply()
    {
        var connection = Substitute.For<INatsConnection>();
        string? sentSubject = null;
        string? sentPayload = null;

        connection
            .RequestAsync<byte[], byte[]>(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<NatsHeaders?>(), Arg.Any<INatsSerialize<byte[]>?>(), Arg.Any<INatsDeserialize<byte[]>?>(), Arg.Any<NatsPubOpts?>(), Arg.Any<NatsSubOpts?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                sentSubject = ci.Arg<string>();
                sentPayload = Encoding.UTF8.GetString(ci.Arg<byte[]>());
                var reply = FakeNatsConnection.CreateMessage(connection, ci.Arg<string>(), "pong");
                return new ValueTask<NatsMsg<byte[]>>(reply);
            });

        var activity = new RequestNatsMessage
        {
            Subject = new("orders.ping"),
            Message = new("ping"),
        };
        var fixture = new ActivityTestFixture(activity);
        fixture.Services.AddScoped<INatsConnectionFactory>(_ => new FakeNatsConnectionFactory(connection));

        var context = await fixture.ExecuteAsync();

        Assert.Equal(ActivityStatus.Completed, context.Status);
        Assert.True(context.HasOutcome("Success"));
        Assert.False(context.HasOutcome("Failure"));
        Assert.Equal("orders.ping", sentSubject);
        Assert.Equal("ping", sentPayload);

        var result = context.GetResult(activity) as Elsa.Nats.Models.NatsMessage;
        Assert.NotNull(result);
        Assert.Equal("pong", result!.Message);
        Assert.Equal("orders.ping", result.Subject);
    }

    // ---------- Timeout / failures ----------

    [Fact]
    public async Task ExecuteAsync_CompletesWithFailureOutcome_WhenRequestTimesOut()
    {
        var connection = Substitute.For<INatsConnection>();
        connection
            .RequestAsync<byte[], byte[]>(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<NatsHeaders?>(), Arg.Any<INatsSerialize<byte[]>?>(), Arg.Any<INatsDeserialize<byte[]>?>(), Arg.Any<NatsPubOpts?>(), Arg.Any<NatsSubOpts?>(), Arg.Any<CancellationToken>())
            .Returns<NatsMsg<byte[]>>(_ => throw new OperationCanceledException("timed out"));

        var activity = new RequestNatsMessage
        {
            Subject = new("orders.ping"),
            Message = new("ping"),
            Timeout = new(TimeSpan.FromSeconds(1)),
        };
        var fixture = new ActivityTestFixture(activity);
        fixture.Services.AddScoped<INatsConnectionFactory>(_ => new FakeNatsConnectionFactory(connection));

        var context = await fixture.ExecuteAsync();

        Assert.Equal(ActivityStatus.Completed, context.Status);
        Assert.Null(context.GetResult(activity));
        Assert.True(context.HasOutcome("Failure"));
        Assert.False(context.HasOutcome("Success"));
    }

    [Fact]
    public async Task ExecuteAsync_CompletesWithFailureOutcome_WhenRequestThrows()
    {
        var connection = Substitute.For<INatsConnection>();
        connection
            .RequestAsync<byte[], byte[]>(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<NatsHeaders?>(), Arg.Any<INatsSerialize<byte[]>?>(), Arg.Any<INatsDeserialize<byte[]>?>(), Arg.Any<NatsPubOpts?>(), Arg.Any<NatsSubOpts?>(), Arg.Any<CancellationToken>())
            .Returns<NatsMsg<byte[]>>(_ => throw new InvalidOperationException("connection lost"));

        var activity = new RequestNatsMessage
        {
            Subject = new("orders.ping"),
            Message = new("ping"),
        };
        var fixture = new ActivityTestFixture(activity);
        fixture.Services.AddScoped<INatsConnectionFactory>(_ => new FakeNatsConnectionFactory(connection));

        var context = await fixture.ExecuteAsync();

        Assert.Equal(ActivityStatus.Completed, context.Status);
        Assert.Null(context.GetResult(activity));
        Assert.True(context.HasOutcome("Failure"));
    }
}
