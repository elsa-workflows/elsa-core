using System.Globalization;
using Dapper;
using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Options;
using Elsa.Identity.Services;
using Elsa.Persistence.Dapper.Extensions;
using Elsa.Persistence.Dapper.Migrations.Identity;
using Elsa.Persistence.Dapper.Modules.Identity.Records;
using Elsa.Persistence.Dapper.Modules.Identity.Stores;
using Elsa.Persistence.Dapper.Services;
using FluentMigrator.Runner;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Persistence.Dapper.UnitTests;

/// <summary>
/// Durable revoked-session storage on Dapper/SQLite (elsa-core#8588), matching <c>EFCoreRevokedSessionStore</c>:
/// add, exists, delete-expired, tenant-agnostic, never shorten a revocation. The table is created by the Identity
/// V3.13 migration.
/// </summary>
public sealed class DapperRevokedSessionStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 9, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath = Path.Join(Path.GetTempPath(), $"elsa-dapper-revoked-sessions-{Guid.NewGuid():N}.db");
    private readonly string _connectionString;
    private readonly DapperRevokedSessionStore _store;
    private readonly RoleTestTenantAccessor _tenantAccessor = new();
    private readonly SessionRevoker _revoker;
    private readonly MutableClock _clock = new() { UtcNow = Now };

    public DapperRevokedSessionStoreTests()
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString();
        MigrateUp();
        _store = new DapperRevokedSessionStore(new Store<RevokedSessionRecord>(new SqliteDbConnectionProvider(_connectionString), _tenantAccessor, "RevokedSessions"));
        _revoker = new(_store, _clock, Microsoft.Extensions.Options.Options.Create(new IdentityTokenOptions()));
    }

    public void Dispose() => File.Delete(_databasePath);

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
    public async Task ExtendingByLessThanOneMillisecondTerminatesWithAnEquivalentStoredExpiry()
    {
        using var grant = SharedTenantWriteScope.Enter<RevokedSession>();
        var earlier = Now.AddHours(2).AddTicks(1);
        var later = earlier.AddTicks(2);

        await _store.AddOrExtendAsync(Revocation("session-a", earlier));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _store.AddOrExtendAsync(Revocation("session-a", later), timeout.Token);

        Assert.True(await _store.ExistsAsync("session-a"));
        await AssertRevokedUntilAsync("session-a", later);
    }

    [Fact]
    public async Task ExtendingAcrossARoundedMillisecondStoresTheRequestedExpiry()
    {
        using var grant = SharedTenantWriteScope.Enter<RevokedSession>();
        var second = new DateTimeOffset(2026, 12, 31, 2, 0, 1, TimeSpan.Zero);
        var stored = second.AddTicks(9999);
        var requested = second.AddTicks(10010);

        await _store.AddOrExtendAsync(Revocation("session-a", stored));
        await _store.AddOrExtendAsync(Revocation("session-a", requested));

        Assert.Equal(requested, ReadExpiresAt("session-a"));
    }

    [Fact]
    public async Task SequentialAddOrExtendWithSubMillisecondExpiriesDoesNotThrow()
    {
        using var grant = SharedTenantWriteScope.Enter<RevokedSession>();
        var first = Now.AddHours(2).AddTicks(3);
        var second = first.AddTicks(7);

        var exception = await Record.ExceptionAsync(async () =>
        {
            await _store.AddOrExtendAsync(Revocation("session-a", first));
            await _store.AddOrExtendAsync(Revocation("session-a", second));
        });

        Assert.Null(exception);
        Assert.Equal(second, ReadExpiresAt("session-a"));
    }

    [Fact]
    public async Task AddOrExtendUnderThaiCultureStoresTheRequestedExpiry()
    {
        using var grant = SharedTenantWriteScope.Enter<RevokedSession>();
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUICulture = CultureInfo.CurrentUICulture;
        var stored = Now.AddHours(2).AddTicks(9999);
        var requested = Now.AddHours(2).AddTicks(10010);

        try
        {
            var thai = CultureInfo.GetCultureInfo("th-TH");
            CultureInfo.CurrentCulture = thai;
            CultureInfo.CurrentUICulture = thai;

            await _store.AddOrExtendAsync(Revocation("session-a", stored));
            await _store.AddOrExtendAsync(Revocation("session-a", requested));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUICulture;
        }

        Assert.Equal(requested, ReadExpiresAt("session-a"));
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
    public void UseDapperOverridesIdentityFeatureRevokedSessionStore()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddElsa(elsa =>
        {
            elsa.UseIdentity(identity =>
            {
                identity.TokenOptions = options => options.SigningKey = "test-signing-key-with-at-least-32-chars";
                identity.UseDapper();
            });
            elsa.UseDapper(dapper => dapper.DbConnectionProvider = _ => new SqliteDbConnectionProvider(_connectionString));
        });
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<DapperRevokedSessionStore>(scope.ServiceProvider.GetRequiredService<IRevokedSessionStore>());
    }

    [Fact]
    public void MigrationCreatesTheTablePrimaryKeyAndExpiresAtIndex()
    {
        using var connection = new SqliteConnection(_connectionString);
        var columns = connection.Query<string>("SELECT name FROM pragma_table_info('RevokedSessions')").ToList();
        var pk = connection.Query<string>("SELECT name FROM pragma_table_info('RevokedSessions') WHERE pk = 1").ToList();

        Assert.Equal(["Id", "RevokedAt", "ExpiresAt", "TenantId"], columns);
        Assert.Equal(["Id"], pk);
        Assert.Equal(1, connection.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = @name",
            new { name = V3_13.ExpiresAtIndex }));
    }

    [Fact]
    public void ReplayingTheMigrationWhenTheTableExistsDoesNotFail()
    {
        // Arrange: seed a row, then forget V3_13 so the next MigrateUp actually replays 30007.
        using (var connection = new SqliteConnection(_connectionString))
        {
            connection.Execute(
                """
                INSERT INTO RevokedSessions (Id, RevokedAt, ExpiresAt, TenantId)
                VALUES (@Id, @RevokedAt, @ExpiresAt, @TenantId)
                """,
                new
                {
                    Id = "session-existing",
                    RevokedAt = Now.ToString("O", CultureInfo.InvariantCulture),
                    ExpiresAt = Now.AddHours(2).ToString("O", CultureInfo.InvariantCulture),
                    TenantId = Tenant.AgnosticTenantId
                });
            connection.Execute("DELETE FROM VersionInfo WHERE Version = 30007");
        }

        // Act
        var exception = Record.Exception(MigrateUp);

        // Assert: the existence guard keeps the table and the seeded row.
        Assert.Null(exception);
        Assert.Equal(1, CountTables());
        using (var connection = new SqliteConnection(_connectionString))
        {
            var remaining = connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM RevokedSessions WHERE Id = @id",
                new { id = "session-existing" });
            Assert.Equal(1, remaining);
        }
    }

    private async Task AssertRevokedUntilAsync(string sessionId, DateTimeOffset expiresAt)
    {
        await _store.DeleteExpiredAsync(expiresAt.AddMilliseconds(-1));
        Assert.True(await _store.ExistsAsync(sessionId));

        await _store.DeleteExpiredAsync(expiresAt.AddMilliseconds(1));
        Assert.False(await _store.ExistsAsync(sessionId));
    }

    private DateTimeOffset ReadExpiresAt(string sessionId)
    {
        using (var connection = new SqliteConnection(_connectionString))
        {
            var value = connection.ExecuteScalar("SELECT ExpiresAt FROM RevokedSessions WHERE Id = @id", new { id = sessionId });
            Assert.NotNull(value);
            return value switch
            {
                DateTimeOffset dto => dto,
                DateTime dt => dt.Kind == DateTimeKind.Unspecified
                    ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc))
                    : new DateTimeOffset(dt),
                string s => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                _ => throw new InvalidCastException($"Cannot convert {value.GetType()} to DateTimeOffset.")
            };
        }
    }

    private static RevokedSession Revocation(string sessionId, DateTimeOffset expiresAt) =>
        new() { Id = sessionId, TenantId = Tenant.AgnosticTenantId, RevokedAt = Now, ExpiresAt = expiresAt };

    private void MigrateUp()
    {
        using var services = new ServiceCollection()
            .AddFluentMigratorCore()
            .ConfigureRunner(rb => rb
                .AddSQLite()
                .WithGlobalConnectionString(_connectionString)
                .ScanIn(typeof(Initial).Assembly).For.Migrations())
            .BuildServiceProvider(false);
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateUp();
    }

    private long CountTables()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'RevokedSessions'");
    }

    private sealed class MutableClock : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; }
    }
}
