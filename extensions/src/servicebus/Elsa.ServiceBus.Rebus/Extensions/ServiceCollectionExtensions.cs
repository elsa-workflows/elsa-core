using Elsa.ServiceBus.Rebus.Services;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Handlers;

namespace Elsa.ServiceBus.Rebus.Extensions;

/// <summary>
/// Lets other features subscribe to Rebus broadcasts.
/// </summary>
public static class RebusBroadcastServiceCollectionExtensions
{
    /// <summary>
    /// Registers <typeparamref name="THandler"/> to handle <typeparamref name="TMessage"/> broadcasts and subscribes the
    /// shell's broadcast bus to that message type when it starts. Publish with
    /// <see cref="RebusBroadcastBus.PublishAsync{TMessage}"/>; every running instance of the shell handles the message.
    /// </summary>
    public static IServiceCollection AddRebusBroadcastHandler<TMessage, THandler>(this IServiceCollection services)
        where TMessage : notnull
        where THandler : class, IHandleMessages<TMessage>
    {
        services.AddTransient<IHandleMessages<TMessage>, THandler>();
        services.AddSingleton(new BroadcastSubscription(typeof(TMessage)));
        return services;
    }
}
