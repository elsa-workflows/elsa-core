using Microsoft.Extensions.DependencyInjection;
using Rebus.Activation;
using Rebus.Handlers;
using Rebus.Transport;

namespace Elsa.ServiceBus.Rebus.Services;

/// <summary>
/// Resolves broadcast handlers from the shell's service provider, in a scope that lives as long as the message is handled.
/// </summary>
public class BroadcastHandlerActivator(IServiceProvider provider) : IHandlerActivator
{
    /// <inheritdoc />
    public Task<IEnumerable<IHandleMessages<TMessage>>> GetHandlers<TMessage>(TMessage message, ITransactionContext transactionContext)
    {
        var scope = provider.CreateScope();
        transactionContext.OnDisposed(_ => scope.Dispose());

        IEnumerable<IHandleMessages<TMessage>> handlers = scope.ServiceProvider.GetServices<IHandleMessages<TMessage>>().ToList();
        return Task.FromResult(handlers);
    }
}
