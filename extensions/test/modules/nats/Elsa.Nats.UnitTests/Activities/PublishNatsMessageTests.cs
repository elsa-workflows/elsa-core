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

public class PublishNatsMessageTests
{
    private static (INatsConnection Connection, List<(string Subject, byte[] Data, NatsHeaders? Headers, string? ReplyTo)> Published) CreateConnection()
    {
        var published = new List<(string, byte[], NatsHeaders?, string?)>();
        var connection = Substitute.For<INatsConnection>();

        connection
            .PublishAsync<byte[]>(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<NatsHeaders?>(), Arg.Any<string?>(), Arg.Any<INatsSerialize<byte[]>>(), Arg.Any<NatsPubOpts?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                published.Add((ci.ArgAt<string>(0), ci.ArgAt<byte[]>(1), ci.ArgAt<NatsHeaders?>(2), ci.ArgAt<string?>(3)));
                return new ValueTask();
            });

        return (connection, published);
    }

    // ---------- Precondition failures ----------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("orders.*")]
    [InlineData("orders.>")]
    [InlineData("orders..new")]
    public async Task ExecuteAsync_CompletesWithFailureOutcome_WhenSubjectIsInvalid(string subject)
    {
        var (connection, published) = CreateConnection();

        var activity = new PublishNatsMessage
        {
            Subject = new(subject),
            Message = new("hello"),
        };
        var fixture = new ActivityTestFixture(activity);
        fixture.Services.AddScoped<INatsConnectionFactory>(_ => new FakeNatsConnectionFactory(connection));

        var context = await fixture.ExecuteAsync();

        Assert.Equal(ActivityStatus.Completed, context.Status);
        Assert.Equal(false, context.GetResult(activity));
        Assert.True(context.HasOutcome("Failure"));
        Assert.False(context.HasOutcome("Success"));
        Assert.Empty(published);
    }

    [Fact]
    public async Task ExecuteAsync_CompletesWithFailureOutcome_WhenMessageIsNull()
    {
        var (connection, published) = CreateConnection();

        var activity = new PublishNatsMessage
        {
            Subject = new("orders.new"),
            Message = new((string)null!),
        };
        var fixture = new ActivityTestFixture(activity);
        fixture.Services.AddScoped<INatsConnectionFactory>(_ => new FakeNatsConnectionFactory(connection));

        var context = await fixture.ExecuteAsync();

        Assert.Equal(ActivityStatus.Completed, context.Status);
        Assert.Equal(false, context.GetResult(activity));
        Assert.True(context.HasOutcome("Failure"));
        Assert.Empty(published);
    }

    // ---------- Publishing ----------

    [Fact]
    public async Task ExecuteAsync_CompletesWithSuccessOutcome_AndPublishesPayload()
    {
        var (connection, published) = CreateConnection();

        var activity = new PublishNatsMessage
        {
            Subject = new("orders.new"),
            Message = new("hello nats"),
        };
        var fixture = new ActivityTestFixture(activity);
        fixture.Services.AddScoped<INatsConnectionFactory>(_ => new FakeNatsConnectionFactory(connection));

        var context = await fixture.ExecuteAsync();

        Assert.Equal(ActivityStatus.Completed, context.Status);
        Assert.Equal(true, context.GetResult(activity));
        Assert.True(context.HasOutcome("Success"));
        Assert.False(context.HasOutcome("Failure"));
        Assert.Single(published);
        Assert.Equal("orders.new", published[0].Subject);
        Assert.Equal("hello nats", Encoding.UTF8.GetString(published[0].Data));
        Assert.Null(published[0].ReplyTo);
    }

    [Fact]
    public async Task ExecuteAsync_PublishesHeadersAndReplyTo_WhenProvided()
    {
        var (connection, published) = CreateConnection();

        var activity = new PublishNatsMessage
        {
            Subject = new("orders.reply"),
            Message = new("done"),
            Headers = new(new Dictionary<string, object> { ["correlation-id"] = "42" }),
            ReplyTo = new("_INBOX.reply"),
        };
        var fixture = new ActivityTestFixture(activity);
        fixture.Services.AddScoped<INatsConnectionFactory>(_ => new FakeNatsConnectionFactory(connection));

        await fixture.ExecuteAsync();

        Assert.Single(published);
        Assert.Equal("_INBOX.reply", published[0].ReplyTo);
        Assert.NotNull(published[0].Headers);
        Assert.True(published[0].Headers!.TryGetLastValue("correlation-id", out var correlationId));
        Assert.Equal("42", correlationId);
    }

    [Fact]
    public async Task ExecuteAsync_CompletesWithFailureOutcome_WhenPublishThrows()
    {
        var connection = Substitute.For<INatsConnection>();
        connection
            .PublishAsync<byte[]>(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<NatsHeaders?>(), Arg.Any<string?>(), Arg.Any<INatsSerialize<byte[]>>(), Arg.Any<NatsPubOpts?>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new InvalidOperationException("connection lost"));

        var activity = new PublishNatsMessage
        {
            Subject = new("orders.new"),
            Message = new("hello"),
        };
        var fixture = new ActivityTestFixture(activity);
        fixture.Services.AddScoped<INatsConnectionFactory>(_ => new FakeNatsConnectionFactory(connection));

        var context = await fixture.ExecuteAsync();

        Assert.Equal(ActivityStatus.Completed, context.Status);
        Assert.Equal(false, context.GetResult(activity));
        Assert.True(context.HasOutcome("Failure"));
        Assert.False(context.HasOutcome("Success"));
    }
}
