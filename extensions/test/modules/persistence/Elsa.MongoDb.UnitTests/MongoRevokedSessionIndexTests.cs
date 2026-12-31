using Elsa.Identity.Entities;
using Elsa.Persistence.MongoDb.Modules.Identity;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Elsa.MongoDb.UnitTests;

/// <summary>
/// The Identity <c>ExpiresAt</c> index on <c>revoked_sessions</c>, created the same way as the other Identity Mongo indexes (elsa-core#8588).
/// </summary>
public sealed class MongoRevokedSessionIndexTests : IClassFixture<RoleMongoFixture>, IDisposable
{
    private readonly MongoClient _client;
    private readonly IMongoCollection<RevokedSession> _revokedSessions;

    public MongoRevokedSessionIndexTests(RoleMongoFixture fixture)
    {
        _client = new MongoClient(fixture.ConnectionString);
        var database = _client.GetDatabase($"elsa-revoked-session-indexes-{Guid.NewGuid():N}");
        _revokedSessions = database.GetCollection<RevokedSession>("revoked_sessions");
    }

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task CreateIndicesAddsAnExpiresAtIndexAndIsIdempotent()
    {
        await RunCreateIndicesAsync();
        Assert.True((await ListIndexNamesAsync()).SetEquals(["_id_", "ExpiresAt_1"]));

        await RunCreateIndicesAsync();
        Assert.True((await ListIndexNamesAsync()).SetEquals(["_id_", "ExpiresAt_1"]));
    }

    private async Task RunCreateIndicesAsync()
    {
        var services = new ServiceCollection().AddSingleton(_revokedSessions);
        await using var provider = services.BuildServiceProvider();
        await new CreateIndices(provider).StartAsync(CancellationToken.None);
    }

    private async Task<HashSet<string>> ListIndexNamesAsync()
    {
        using var cursor = await _revokedSessions.Indexes.ListAsync();
        return (await cursor.ToListAsync())
            .Where(index => index.TryGetValue("name", out var name) && name.BsonType == BsonType.String)
            .Select(index => index["name"].AsString)
            .ToHashSet(StringComparer.Ordinal);
    }
}
