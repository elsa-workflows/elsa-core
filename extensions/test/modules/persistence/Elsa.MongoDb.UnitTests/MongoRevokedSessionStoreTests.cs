using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Entities;
using Elsa.Identity.Options;
using Elsa.Identity.Services;
using Elsa.Persistence.MongoDb.Common;
using Elsa.Persistence.MongoDb.Modules.Identity;
using MongoDB.Driver;

namespace Elsa.MongoDb.UnitTests;

/// <summary>
/// Durable revoked-session storage on MongoDB (elsa-core#8588), matching <c>EFCoreRevokedSessionStore</c>:
/// add, exists, delete-expired, tenant-agnostic, never shorten a revocation.
/// </summary>
public sealed class MongoRevokedSessionStoreTests : IClassFixture<RoleMongoFixture>, IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 9, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly MongoClient _client;
    private readonly MongoRevokedSessionStore _store;
    private readonly RoleTestTenantAccessor _tenantAccessor = new();
    private readonly SessionRevoker _revoker;
    private readonly MutableClock _clock = new() { UtcNow = Now };

    public MongoRevokedSessionStoreTests(RoleMongoFixture fixture)
    {
        _client = new MongoClient(fixture.ConnectionString);
        var database = _client.GetDatabase($"elsa-revoked-sessions-{Guid.NewGuid():N}");
        _store = new MongoRevokedSessionStore(new MongoDbStore<RevokedSession>(database.GetCollection<RevokedSession>("revoked_sessions"), _tenantAccessor));
        _revoker = new(_store, _clock, Microsoft.Extensions.Options.Options.Create(new IdentityTokenOptions()));
    }

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task ARevokedSessionIsRevokedWhicheverTenantAsks()
    {
        await _revoker.RevokeAsync(new("session-a", Now));

        Assert.True(await _revoker.IsRevokedAsync("session-a"));
        Assert.False(await _revoker.IsRevokedAsync("session-b"));

        using (_tenantAccessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
        {
            Assert.True(await _revoker.IsRevokedAsync("session-a"));
        }

        using (_tenantAccessor.PushContext(null))
        {
            Assert.True(await _revoker.IsRevokedAsync("session-a"));
        }
    }

    [Fact]
    public async Task ExistsIsFalseForAnUnknownSession()
    {
        Assert.False(await _store.ExistsAsync("missing"));
    }

    [Fact]
    public async Task RevokingASessionAgainSucceeds()
    {
        await _revoker.RevokeAsync(new("session-a", Now));
        _clock.UtcNow += TimeSpan.FromMinutes(1);

        await _revoker.RevokeAsync(new("session-a", Now));

        Assert.True(await _revoker.IsRevokedAsync("session-a"));
    }

    [Fact]
    public async Task RevokingASessionAgainNeverShortensItsRevocation()
    {
        using var grant = SharedTenantWriteScope.Enter<RevokedSession>();
        await _store.AddOrExtendAsync(Revocation("session-a", Now.AddDays(30)));

        await _store.AddOrExtendAsync(Revocation("session-a", Now.AddHours(2)));

        await AssertRevokedUntilAsync("session-a", Now.AddDays(30));
    }

    [Fact]
    public async Task RevokingASessionAgainExtendsItsRevocation()
    {
        using var grant = SharedTenantWriteScope.Enter<RevokedSession>();
        await _store.AddOrExtendAsync(Revocation("session-a", Now.AddHours(2)));

        await _store.AddOrExtendAsync(Revocation("session-a", Now.AddDays(30)));

        await AssertRevokedUntilAsync("session-a", Now.AddDays(30));
    }

    [Fact]
    public async Task DuplicateAddOfTheSameSessionSucceeds()
    {
        using var grant = SharedTenantWriteScope.Enter<RevokedSession>();
        await _store.AddOrExtendAsync(Revocation("session-a", Now.AddHours(2)));
        await _store.AddOrExtendAsync(Revocation("session-a", Now.AddHours(2)));

        Assert.True(await _store.ExistsAsync("session-a"));
        await AssertRevokedUntilAsync("session-a", Now.AddHours(2));
    }

    [Fact]
    public async Task DeleteExpiredKeepsRevocationsThatHaveNotExpired()
    {
        using var grant = SharedTenantWriteScope.Enter<RevokedSession>();
        await _store.AddOrExtendAsync(Revocation("expired", Now.AddMilliseconds(-500)));
        await _store.AddOrExtendAsync(Revocation("expires-just-after", Now.AddMilliseconds(250)));
        await _store.AddOrExtendAsync(Revocation("expires-next-month", Now.AddDays(40)));

        await _store.DeleteExpiredAsync(Now);

        Assert.False(await _store.ExistsAsync("expired"));
        Assert.True(await _store.ExistsAsync("expires-just-after"));
        Assert.True(await _store.ExistsAsync("expires-next-month"));
    }

    [Fact]
    public async Task DeleteExpiredKeepsASessionThatWasExtendedPastTheCutoff()
    {
        using var grant = SharedTenantWriteScope.Enter<RevokedSession>();
        await _store.AddOrExtendAsync(Revocation("session-a", Now.AddMilliseconds(-1)));
        await _store.AddOrExtendAsync(Revocation("session-a", Now.AddDays(1)));

        await _store.DeleteExpiredAsync(Now);

        Assert.True(await _store.ExistsAsync("session-a"));
    }

    [Fact]
    public async Task ConcurrentAddsKeepTheLaterExpiry()
    {
        using var grant = SharedTenantWriteScope.Enter<RevokedSession>();
        var expiries = Enumerable.Range(1, 8).Select(hours => Now.AddHours(hours)).ToArray();

        await Task.WhenAll(expiries.Select(expiresAt => _store.AddOrExtendAsync(Revocation("session-a", expiresAt))));

        Assert.True(await _store.ExistsAsync("session-a"));
        await AssertRevokedUntilAsync("session-a", expiries.Max());
    }

    private async Task AssertRevokedUntilAsync(string sessionId, DateTimeOffset expiresAt)
    {
        await _store.DeleteExpiredAsync(expiresAt.AddMilliseconds(-1));
        Assert.True(await _store.ExistsAsync(sessionId));

        await _store.DeleteExpiredAsync(expiresAt.AddMilliseconds(1));
        Assert.False(await _store.ExistsAsync(sessionId));
    }

    private static RevokedSession Revocation(string sessionId, DateTimeOffset expiresAt) =>
        new() { Id = sessionId, TenantId = Tenant.AgnosticTenantId, RevokedAt = Now, ExpiresAt = expiresAt };

    private sealed class MutableClock : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; }
    }
}
