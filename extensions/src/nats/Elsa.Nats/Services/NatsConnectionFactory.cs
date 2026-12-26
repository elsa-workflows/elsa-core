using System.Collections.Concurrent;
using Elsa.Nats.Contracts;
using Elsa.Nats.Options;
using Microsoft.Extensions.Options;
using NATS.Client.Core;

namespace Elsa.Nats.Services;

internal class NatsConnectionFactory : INatsConnectionFactory, IAsyncDisposable
{
    private readonly NatsOptions _options;
    private readonly ConcurrentDictionary<string, INatsConnection> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _creationSemaphores = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _disposeSemaphore = new(1, 1);
    private bool _disposed;

    public NatsConnectionFactory(IOptions<NatsOptions> options)
    {
        _options = options.Value;
    }

    /// <inheritdoc />
    public async Task<INatsConnection> CreateConnectionAsync(string? connectionName = null, CancellationToken cancellationToken = default)
    {
        connectionName ??= NatsOptions.DefaultConnectionName;

        if (_connections.TryGetValue(connectionName, out var cached))
        {
            return cached;
        }

        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(NatsConnectionFactory));
        }

        // Creation is synchronized per connection name so that a slow connect for one
        // broker does not block callers using other connections.
        var semaphore = _creationSemaphores.GetOrAdd(connectionName, _ => new SemaphoreSlim(1, 1));

        try
        {
            await semaphore.WaitAsync(cancellationToken);
        }
        catch (ObjectDisposedException)
        {
            throw new ObjectDisposedException(nameof(NatsConnectionFactory));
        }

        try
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(NatsConnectionFactory));
            }

            if (_connections.TryGetValue(connectionName, out var connection))
            {
                return connection;
            }

            var connectionOptions = ResolveConnection(connectionName);
            var newConnection = new NatsConnection(connectionOptions);

            try
            {
                await ConnectWithCancellationAsync(newConnection, cancellationToken);
            }
            catch
            {
                await newConnection.DisposeAsync();
                throw;
            }

            if (_disposed)
            {
                await newConnection.DisposeAsync();
                throw new ObjectDisposedException(nameof(NatsConnectionFactory));
            }

            _connections[connectionName] = newConnection;

            return newConnection;
        }
        finally
        {
            try
            {
                semaphore.Release();
            }
            catch (ObjectDisposedException)
            {
                // The factory was disposed while creation was in flight.
            }
        }
    }

    private static async Task ConnectWithCancellationAsync(INatsConnection connection, CancellationToken cancellationToken)
    {
        var connectTask = connection.ConnectAsync().AsTask();

        if (!cancellationToken.CanBeCanceled)
        {
            await connectTask;
            return;
        }

        // The underlying ConnectAsync cannot be cancelled; race it against cancellation.
        // On cancellation the caller disposes the connection, which terminates the connect operation.
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var cancellationRegistration = cancellationToken.Register(static state =>
        {
            ((TaskCompletionSource)state!).TrySetResult();
        }, cancelled);

        var completed = await Task.WhenAny(connectTask, cancelled.Task);

        if (completed != connectTask)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        await connectTask;
    }

    /// <summary>
    /// Resolves the client options for a named connection from the configured options.
    /// </summary>
    public NatsOpts ResolveConnection(string? connectionName)
    {
        var name = connectionName ?? NatsOptions.DefaultConnectionName;

        if (!_options.Connections.TryGetValue(name, out var connectionOptions))
        {
            throw new InvalidOperationException(
                $"No NATS connection named '{name}' was found. " +
                "Configure connections using UseNats(nats => nats.ConfigureOptions = o => o.AddConnection(...)).");
        }

        return connectionOptions;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _disposeSemaphore.WaitAsync();

        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }
        finally
        {
            _disposeSemaphore.Release();
        }

        // Wait for pending connection creations to settle so they cannot add
        // connected clients after the cache has been cleared.
        foreach (var semaphore in _creationSemaphores.Values)
        {
            await semaphore.WaitAsync();
            semaphore.Release();
        }

        foreach (var connection in _connections.Values)
        {
            await connection.DisposeAsync();
        }

        _connections.Clear();

        foreach (var semaphore in _creationSemaphores.Values)
        {
            semaphore.Dispose();
        }

        // _disposeSemaphore is intentionally not disposed so that repeated disposal calls remain harmless.
    }
}
