using Elsa.Identity.Entities;
using Elsa.Persistence.MongoDb.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;

namespace Elsa.Persistence.MongoDb.Modules.Identity;

internal class CreateIndices(IServiceProvider serviceProvider) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = serviceProvider.CreateScope();
        await Task.WhenAll(
            CreateApplicationIndices(scope, cancellationToken),
            CreateUserIndices(scope, cancellationToken),
            CreateRoleIndices(scope, cancellationToken),
            CreateRevokedSessionIndices(scope, cancellationToken));
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    private static Task CreateApplicationIndices(IServiceScope serviceScope, CancellationToken cancellationToken)
    {
        var applicationCollection = serviceScope.ServiceProvider.GetService<IMongoCollection<Application>>();
        if (applicationCollection == null)
        {
            return Task.CompletedTask;
        }

        var logger = GetLogger(serviceScope);

        return IndexHelpers.CreateAsync(
            applicationCollection,
            async (collection, indexBuilder) =>
            {
                await TenantNameIndexMigration.EnsureAsync(collection, indexBuilder, logger, "application", cancellationToken);

                // ClientId stays unique across the whole store (elsa-core#9213): the client is resolved from
                // the incoming credential before the tenant is known, so a lookup cannot apply a tenant filter.
                await collection.Indexes.CreateOneAsync(
                    new CreateIndexModel<Application>(
                        indexBuilder.Ascending(x => x.ClientId),
                        new CreateIndexOptions
                        {
                            Unique = true
                        }),
                    cancellationToken: cancellationToken);
            });
    }

    private static Task CreateRevokedSessionIndices(IServiceScope serviceScope, CancellationToken cancellationToken)
    {
        var revokedSessionCollection = serviceScope.ServiceProvider.GetService<IMongoCollection<RevokedSession>>();
        if (revokedSessionCollection == null)
        {
            return Task.CompletedTask;
        }

        return IndexHelpers.CreateAsync(
            revokedSessionCollection,
            async (collection, indexBuilder) =>
                await collection.Indexes.CreateOneAsync(
                    new CreateIndexModel<RevokedSession>(indexBuilder.Ascending(x => x.ExpiresAt)),
                    cancellationToken: cancellationToken));
    }

    private static Task CreateUserIndices(IServiceScope serviceScope, CancellationToken cancellationToken)
    {
        var userCollection = serviceScope.ServiceProvider.GetService<IMongoCollection<User>>();
        if (userCollection == null)
        {
            return Task.CompletedTask;
        }

        var logger = GetLogger(serviceScope);

        return IndexHelpers.CreateAsync(
            userCollection,
            (collection, indexBuilder) => TenantNameIndexMigration.EnsureAsync(collection, indexBuilder, logger, "user", cancellationToken));
    }

    private static Task CreateRoleIndices(IServiceScope serviceScope, CancellationToken cancellationToken)
    {
        var roleCollection = serviceScope.ServiceProvider.GetService<IMongoCollection<Role>>();
        if (roleCollection == null)
        {
            return Task.CompletedTask;
        }

        var logger = GetLogger(serviceScope);

        return IndexHelpers.CreateAsync(
            roleCollection,
            (collection, indexBuilder) => TenantNameIndexMigration.EnsureAsync(collection, indexBuilder, logger, "role", cancellationToken));
    }

    private static ILogger GetLogger(IServiceScope serviceScope) =>
        serviceScope.ServiceProvider.GetService<ILogger<CreateIndices>>() ?? NullLogger<CreateIndices>.Instance;
}
