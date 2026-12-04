using System.Text;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Elsa.Dispatch.Spike.Tests.Infrastructure;

public sealed class ErrorQueueListener : IAsyncDisposable
{
    private readonly IConnection _connection;
    private readonly IChannel _channel;

    private ErrorQueueListener(IConnection connection, IChannel channel)
    {
        _connection = connection;
        _channel = channel;
    }

    public static async Task<ErrorQueueListener> StartAsync(string connectionString, string errorQueueName, DispatchProbe probe, CancellationToken cancellationToken = default)
    {
        var factory = new ConnectionFactory { Uri = new Uri(connectionString) };
        var connection = await factory.CreateConnectionAsync(cancellationToken);
        var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(errorQueueName, durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, args) =>
        {
            probe.RecordErrorQueue(Encoding.UTF8.GetString(args.Body.ToArray()));
            probe.NotifyErrorQueue();
            return Task.CompletedTask;
        };

        await channel.BasicConsumeAsync(errorQueueName, autoAck: true, consumer, cancellationToken);
        return new ErrorQueueListener(connection, channel);
    }

    public async ValueTask DisposeAsync()
    {
        await _channel.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
