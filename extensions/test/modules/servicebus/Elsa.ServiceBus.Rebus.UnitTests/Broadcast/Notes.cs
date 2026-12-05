using System.Threading.Channels;
using Elsa.ServiceBus.Rebus.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Handlers;

namespace Elsa.ServiceBus.Rebus.UnitTests.Broadcast;

/// <summary>A broadcast message that the test instances handle by putting its label in their <see cref="Inbox"/>.</summary>
public record Note(string Label);

/// <summary>The notes that one instance has handled, in order.</summary>
public sealed class Inbox
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly Channel<string> _channel = Channel.CreateUnbounded<string>();

    public void Add(string label) => _channel.Writer.TryWrite(label);

    public async Task<string> NextAsync() => await _channel.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
}

public sealed class NoteHandler(Inbox inbox) : IHandleMessages<Note>
{
    public Task Handle(Note message)
    {
        inbox.Add(message.Label);
        return Task.CompletedTask;
    }
}

internal static class Notes
{
    public static void Add(IServiceCollection services)
    {
        services.AddSingleton<Inbox>();
        services.AddRebusBroadcastHandler<Note, NoteHandler>();
    }

    public static Task<string> NextAsync(this BroadcastInstance instance) => instance.Provider.GetRequiredService<Inbox>().NextAsync();
}
