using Elsa.Identity.Entities;
using Elsa.Persistence.MongoDb.Modules.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Elsa.MongoDb.UnitTests;

/// <summary>
/// Replacing the store-wide unique user and application name indexes <c>Name_1</c> with the per-tenant
/// <c>TenantId_1_Name_1</c> on a database created by an earlier version (elsa-core#8617). Application ClientId stays
/// unique across the store.
/// </summary>
public sealed class MongoIdentityNameIndexMigrationTests : IClassFixture<RoleMongoFixture>, IDisposable
{
    private readonly MongoClient _client;
    private readonly IMongoCollection<User> _users;
    private readonly IMongoCollection<Application> _applications;

    public MongoIdentityNameIndexMigrationTests(RoleMongoFixture fixture)
    {
        _client = new MongoClient(fixture.ConnectionString);
        var database = _client.GetDatabase($"elsa-identity-name-indexes-{Guid.NewGuid():N}");
        _users = database.GetCollection<User>("users");
        _applications = database.GetCollection<Application>("applications");
    }

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task ExistingDataMigratesIdempotentlyAndAllowsTheSameNameAcrossTenants()
    {
        await SeedEarlierVersionShapeAsync();
        Assert.True((await ListIndexNamesAsync(_users)).SetEquals(["_id_", "Name_1", "TenantId_1"]));
        Assert.True((await ListIndexNamesAsync(_applications)).SetEquals(["_id_", "ClientId_1", "Name_1", "TenantId_1"]));

        var logger = new CollectingLogger();
        await RunCreateIndicesAsync(logger);

        Assert.True((await ListIndexNamesAsync(_users)).SetEquals(["_id_", "TenantId_1", "TenantId_1_Name_1"]));
        Assert.True((await ListIndexNamesAsync(_applications)).SetEquals(["_id_", "ClientId_1", "TenantId_1", "TenantId_1_Name_1"]));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("Dropped", StringComparison.Ordinal) && e.Message.Contains("Name_1", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Debug && e.Message.Contains("Created", StringComparison.Ordinal) && e.Message.Contains(TenantNameIndexes.TenantIdNameUnique, StringComparison.Ordinal));

        await _users.InsertOneAsync(User("user-b", "alice", "tenant-b"));
        Assert.Equal(["tenant-a", "tenant-b"], (await _users.Find(x => x.Name == "alice").ToListAsync()).Select(x => x.TenantId).Order());

        var userDuplicate = await Record.ExceptionAsync(() => _users.InsertOneAsync(User("user-a-dup", "alice", "tenant-a")));
        Assert.NotNull(userDuplicate);
        Assert.True(MongoErrors.IsDuplicateKey(userDuplicate), userDuplicate.ToString());

        await _applications.InsertOneAsync(Application("app-b", "console", "console-client-b", "tenant-b"));
        Assert.Equal(["tenant-a", "tenant-b"], (await _applications.Find(x => x.Name == "console").ToListAsync()).Select(x => x.TenantId).Order());

        var applicationDuplicate = await Record.ExceptionAsync(() => _applications.InsertOneAsync(Application("app-a-dup", "console", "console-client-dup", "tenant-a")));
        Assert.NotNull(applicationDuplicate);
        Assert.True(MongoErrors.IsDuplicateKey(applicationDuplicate), applicationDuplicate.ToString());

        var sharedClientId = await Record.ExceptionAsync(() => _applications.InsertOneAsync(Application("app-shared-client", "other", "console-client", "tenant-b")));
        Assert.NotNull(sharedClientId);
        Assert.True(MongoErrors.IsDuplicateKey(sharedClientId), sharedClientId.ToString());

        logger.Entries.Clear();
        await RunCreateIndicesAsync(logger);

        Assert.True((await ListIndexNamesAsync(_users)).SetEquals(["_id_", "TenantId_1", "TenantId_1_Name_1"]));
        Assert.True((await ListIndexNamesAsync(_applications)).SetEquals(["_id_", "ClientId_1", "TenantId_1", "TenantId_1_Name_1"]));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Debug && e.Message.Contains("already present", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Debug && e.Message.Contains("was not found", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Entries, e => e.Level > LogLevel.Debug);
    }

    [Fact]
    public async Task NodesStartingTogetherAllSucceed()
    {
        await SeedEarlierVersionShapeAsync();
        var loggers = Enumerable.Range(0, 4).Select(_ => new CollectingLogger()).ToList();

        var exception = await Record.ExceptionAsync(() => Task.WhenAll(loggers.Select(RunCreateIndicesAsync)));

        Assert.Null(exception);
        Assert.True((await ListIndexNamesAsync(_users)).SetEquals(["_id_", "TenantId_1", "TenantId_1_Name_1"]));
        Assert.True((await ListIndexNamesAsync(_applications)).SetEquals(["_id_", "ClientId_1", "TenantId_1", "TenantId_1_Name_1"]));
    }

    [Fact]
    public async Task AnExistingCompoundIndexIsEnsuredBeforeTheLegacyIndexIsDropped()
    {
        await SeedEarlierVersionShapeAsync();
        await _users.Indexes.CreateOneAsync(new CreateIndexModel<User>(
            Builders<User>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.Name),
            new CreateIndexOptions { Unique = true, Name = TenantNameIndexes.TenantIdNameUnique }));
        await _applications.Indexes.CreateOneAsync(new CreateIndexModel<Application>(
            Builders<Application>.IndexKeys.Ascending(x => x.TenantId).Ascending(x => x.Name),
            new CreateIndexOptions { Unique = true, Name = TenantNameIndexes.TenantIdNameUnique }));

        var logger = new CollectingLogger();
        await RunCreateIndicesAsync(logger);

        Assert.True((await ListIndexNamesAsync(_users)).SetEquals(["_id_", "TenantId_1", "TenantId_1_Name_1"]));
        Assert.True((await ListIndexNamesAsync(_applications)).SetEquals(["_id_", "ClientId_1", "TenantId_1", "TenantId_1_Name_1"]));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Debug && e.Message.Contains("already present", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("Dropped", StringComparison.Ordinal) && e.Message.Contains("Name_1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFreshDatabaseGetsOnlyThePerTenantNameIndexAndAStoreWideClientIdIndex()
    {
        var logger = new CollectingLogger();
        await RunCreateIndicesAsync(logger);

        Assert.True((await ListIndexNamesAsync(_users)).SetEquals(["_id_", "TenantId_1", "TenantId_1_Name_1"]));
        Assert.True((await ListIndexNamesAsync(_applications)).SetEquals(["_id_", "ClientId_1", "TenantId_1", "TenantId_1_Name_1"]));
        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Information);
    }

    private async Task SeedEarlierVersionShapeAsync()
    {
        await _users.Indexes.CreateManyAsync(
        [
            new CreateIndexModel<User>(Builders<User>.IndexKeys.Ascending(x => x.Name), new CreateIndexOptions { Unique = true }),
            new CreateIndexModel<User>(Builders<User>.IndexKeys.Ascending(x => x.TenantId))
        ]);
        await _applications.Indexes.CreateManyAsync(
        [
            new CreateIndexModel<Application>(Builders<Application>.IndexKeys.Ascending(x => x.ClientId), new CreateIndexOptions { Unique = true }),
            new CreateIndexModel<Application>(Builders<Application>.IndexKeys.Ascending(x => x.Name), new CreateIndexOptions { Unique = true }),
            new CreateIndexModel<Application>(Builders<Application>.IndexKeys.Ascending(x => x.TenantId))
        ]);

        await _users.InsertOneAsync(User("user-a", "alice", "tenant-a"));
        await _applications.InsertOneAsync(Application("app-a", "console", "console-client", "tenant-a"));
    }

    private async Task RunCreateIndicesAsync(CollectingLogger logger)
    {
        var services = new ServiceCollection()
            .AddSingleton(_users)
            .AddSingleton(_applications)
            .AddSingleton<ILogger<CreateIndices>>(logger);
        await using var provider = services.BuildServiceProvider();
        await new CreateIndices(provider).StartAsync(CancellationToken.None);
    }

    private static async Task<HashSet<string>> ListIndexNamesAsync<T>(IMongoCollection<T> collection)
    {
        using var cursor = await collection.Indexes.ListAsync();
        return (await cursor.ToListAsync())
            .Where(index => index.TryGetValue("name", out var name) && name.BsonType == BsonType.String)
            .Select(index => index["name"].AsString)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static User User(string id, string name, string tenantId) => new()
    {
        Id = id,
        Name = name,
        TenantId = tenantId
    };

    private static Application Application(string id, string name, string clientId, string tenantId) => new()
    {
        Id = id,
        Name = name,
        ClientId = clientId,
        TenantId = tenantId,
        HashedApiKey = "k",
        HashedApiKeySalt = "s",
        HashedClientSecret = "c",
        HashedClientSecretSalt = "cs"
    };

    private sealed class CollectingLogger : ILogger<CreateIndices>
    {
        private readonly Lock _lock = new();
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public List<(LogLevel Level, string Message)> Entries
        {
            get
            {
                lock (_lock)
                {
                    return _entries;
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lock)
            {
                _entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }
}
