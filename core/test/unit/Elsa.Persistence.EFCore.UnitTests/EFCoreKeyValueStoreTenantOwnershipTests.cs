using System.Data;
using Elsa.Common.Multitenancy;
using Elsa.KeyValues.Entities;
using Elsa.KeyValues.Models;
using Elsa.Persistence.EFCore.EntityHandlers;
using Elsa.Persistence.EFCore.Extensions;
using Elsa.Persistence.EFCore.Modules.Runtime;
using Elsa.Persistence.EFCore.Sqlite;
using Elsa.Tenants.Options;
using Elsa.Testing.Shared.Multitenancy;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Persistence.EFCore.UnitTests;

/// <summary>
/// SQLite coverage for <see cref="EFCoreKeyValueStore"/> tenant ownership on save.
/// A named tenant must not overwrite a <c>*</c> key; an agnostic writer still may.
/// </summary>
public class EFCoreKeyValueStoreTenantOwnershipTests
{
    [Fact(DisplayName = "A named tenant cannot overwrite or re-home a * key")]
    public async Task NamedTenant_CannotReplaceAgnosticKey()
    {
        await using var harness = await Harness.CreateAsync(tenancyEnabled: true);
        await harness.SaveAgnosticAsync("star", "shared", "tenant-a");

        using (harness.UseTenant("tenant-b"))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                harness.Store.SaveAsync(Pair("star", "b-value"), CancellationToken.None));

            Assert.Equal(
                "A key-value pair with key 'star' already exists and is owned by another tenant or is tenant-agnostic.",
                error.Message);
        }

        var raw = await harness.FindIgnoringFiltersAsync("star");
        Assert.NotNull(raw);
        Assert.Equal(Tenant.AgnosticTenantId, raw.TenantId);
        Assert.Equal("shared", raw.SerializedValue);

        using (harness.UseTenant("tenant-c"))
        {
            var found = await harness.Store.FindAsync(new KeyValueFilter { Key = "star" }, CancellationToken.None);
            Assert.NotNull(found);
            Assert.Equal("shared", found.SerializedValue);
            Assert.Equal(Tenant.AgnosticTenantId, found.TenantId);
        }
    }

    [Fact(DisplayName = "An agnostic writer can replace a * key and the row stays *")]
    public async Task AgnosticWriter_CanReplaceAgnosticKey()
    {
        await using var harness = await Harness.CreateAsync(tenancyEnabled: true);
        await harness.SaveAgnosticAsync("star", "shared", Tenant.AgnosticTenantId);

        using (harness.UseTenant(Tenant.AgnosticTenantId))
        using (SharedTenantWriteScope.Enter<SerializedKeyValuePair>())
        {
            await harness.Store.SaveAsync(Pair("star", "shared-2", Tenant.AgnosticTenantId), CancellationToken.None);
            await harness.Store.SaveAsync(Pair("star", "shared-3"), CancellationToken.None);
        }

        var raw = await harness.FindIgnoringFiltersAsync("star");
        Assert.NotNull(raw);
        Assert.Equal(Tenant.AgnosticTenantId, raw.TenantId);
        Assert.Equal("shared-3", raw.SerializedValue);
    }

    [Fact(DisplayName = "A new key is stamped with the ambient tenant")]
    public async Task NewKey_StampsAmbientTenant()
    {
        await using var harness = await Harness.CreateAsync(tenancyEnabled: true);

        using (harness.UseTenant("tenant-b"))
            await harness.Store.SaveAsync(Pair("fresh", "b-value"), CancellationToken.None);

        var raw = await harness.FindIgnoringFiltersAsync("fresh");
        Assert.NotNull(raw);
        Assert.Equal("tenant-b", raw.TenantId);
        Assert.Equal("b-value", raw.SerializedValue);
    }

    [Fact(DisplayName = "A same-tenant update keeps the existing TenantId")]
    public async Task SameTenantUpdate_KeepsExistingTenantId()
    {
        await using var harness = await Harness.CreateAsync(tenancyEnabled: true);

        using (harness.UseTenant("tenant-a"))
        {
            await harness.Store.SaveAsync(Pair("owned", "original"), CancellationToken.None);
            await harness.Store.SaveAsync(Pair("owned", "updated", "forged"), CancellationToken.None);
        }

        var raw = await harness.FindIgnoringFiltersAsync("owned");
        Assert.NotNull(raw);
        Assert.Equal("tenant-a", raw.TenantId);
        Assert.Equal("updated", raw.SerializedValue);

        using (harness.UseTenant("tenant-b"))
            Assert.Null(await harness.Store.FindAsync(new KeyValueFilter { Key = "owned" }, CancellationToken.None));
    }

    [Fact(DisplayName = "The default tenant can update a null-tenant row and leaves it visible only to the default tenant")]
    public async Task DefaultTenant_UpdatesNullTenantRowWithoutChangingVisibility()
    {
        await using var harness = await Harness.CreateAsync(tenancyEnabled: true);
        await harness.SeedNullTenantAsync("legacy", "original");

        using (harness.UseTenant(Tenant.DefaultTenantId))
            await harness.Store.SaveAsync(Pair("legacy", "updated"), CancellationToken.None);

        var raw = await harness.FindIgnoringFiltersAsync("legacy");
        Assert.NotNull(raw);
        Assert.Equal("updated", raw.SerializedValue);
        Assert.Equal(Tenant.DefaultTenantId, raw.TenantId);

        using (harness.UseTenant(Tenant.DefaultTenantId))
        {
            var found = await harness.Store.FindAsync(new KeyValueFilter { Key = "legacy" }, CancellationToken.None);
            Assert.NotNull(found);
            Assert.Equal("updated", found.SerializedValue);
        }

        using (harness.UseTenant("tenant-b"))
            Assert.Null(await harness.Store.FindAsync(new KeyValueFilter { Key = "legacy" }, CancellationToken.None));
    }

    [Fact(DisplayName = "With multitenancy disabled, a save updates the value and does not apply the ownership check")]
    public async Task TenancyDisabled_UpdatesValueWithoutOwnershipCheck()
    {
        await using var harness = await Harness.CreateAsync(tenancyEnabled: false);
        await harness.Store.SaveAsync(Pair("star", "shared", Tenant.AgnosticTenantId), CancellationToken.None);
        await harness.Store.SaveAsync(Pair("star", "replaced", Tenant.AgnosticTenantId), CancellationToken.None);
        await harness.Store.SaveAsync(Pair("plain", "original"), CancellationToken.None);
        await harness.Store.SaveAsync(Pair("plain", "updated"), CancellationToken.None);

        var star = await harness.FindIgnoringFiltersAsync("star");
        Assert.NotNull(star);
        Assert.Equal(Tenant.AgnosticTenantId, star.TenantId);
        Assert.Equal("replaced", star.SerializedValue);

        var plain = await harness.FindIgnoringFiltersAsync("plain");
        Assert.NotNull(plain);
        Assert.Null(plain.TenantId);
        Assert.Equal("updated", plain.SerializedValue);
    }

    [Fact(DisplayName = "A named tenant cannot replace another tenant's key")]
    public async Task NamedTenant_CannotReplaceOtherNamedTenant()
    {
        await using var harness = await Harness.CreateAsync(tenancyEnabled: true);

        using (harness.UseTenant("tenant-a"))
            await harness.Store.SaveAsync(Pair("owned", "original"), CancellationToken.None);

        using (harness.UseTenant("tenant-b"))
        {
            var exception = await Record.ExceptionAsync(() =>
                harness.Store.SaveAsync(Pair("owned", "stolen"), CancellationToken.None));
            var sqliteException = exception switch
            {
                DbUpdateException { InnerException: SqliteException inner } => inner,
                SqliteException direct => direct,
                _ => null
            };

            Assert.NotNull(sqliteException);
            Assert.Equal(19, sqliteException.SqliteErrorCode);
        }

        var raw = await harness.FindIgnoringFiltersAsync("owned");
        Assert.NotNull(raw);
        Assert.Equal("tenant-a", raw.TenantId);
        Assert.Equal("original", raw.SerializedValue);
    }

    private static SerializedKeyValuePair Pair(string key, string value, string? tenantId = null) =>
        new()
        {
            Key = key,
            SerializedValue = value,
            TenantId = tenantId
        };

    private sealed class Harness : IAsyncDisposable
    {
        private readonly string _databasePath;
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;

        private Harness(string databasePath, ServiceProvider services, IServiceScope scope, TestTenantAccessor tenantAccessor, EFCoreKeyValueStore store)
        {
            _databasePath = databasePath;
            _services = services;
            _scope = scope;
            TenantAccessor = tenantAccessor;
            Store = store;
        }

        public TestTenantAccessor TenantAccessor { get; }
        public EFCoreKeyValueStore Store { get; }

        public static async Task<Harness> CreateAsync(bool tenancyEnabled)
        {
            var databasePath = Path.Join(Path.GetTempPath(), $"elsa-keyvalue-owner-{Guid.NewGuid():N}.db");
            var tenantAccessor = new TestTenantAccessor();
            var migrationsAssembly = typeof(RuntimeDbContextFactory).Assembly;
            var services = new ServiceCollection()
                .AddLogging()
                .AddSingleton<ITenantAccessor>(tenantAccessor)
                .Configure<TenantsOptions>(options => options.IsEnabled = tenancyEnabled)
                .AddScoped<IEntitySavingHandler, ApplyTenantId>()
                .AddScoped<IEntityModelCreatingHandler, SetTenantIdFilter>()
                .AddSqliteEntityModelCreatingHandlers()
                .AddDbContextFactory<RuntimeElsaDbContext>((_, builder) =>
                {
                    builder.UseElsaSqlite(migrationsAssembly, $"Data Source={databasePath};Default Timeout=30");
                    builder.ReplaceService<IModelCacheKeyFactory, TenancyModelCacheKeyFactory>();
                })
                .Decorate<IDbContextFactory<RuntimeElsaDbContext>, TenantAwareDbContextFactory<RuntimeElsaDbContext>>()
                .AddScoped<Store<RuntimeElsaDbContext, SerializedKeyValuePair>>()
                .AddScoped<EFCoreKeyValueStore>()
                .BuildServiceProvider();

            await using (var dbContext = await services.GetRequiredService<IDbContextFactory<RuntimeElsaDbContext>>().CreateDbContextAsync())
                await dbContext.Database.EnsureCreatedAsync();

            var scope = services.CreateScope();
            return new(databasePath, services, scope, tenantAccessor, scope.ServiceProvider.GetRequiredService<EFCoreKeyValueStore>());
        }

        public IDisposable UseTenant(string tenantId) =>
            TenantAccessor.PushContext(new Tenant { Id = tenantId, Name = tenantId });

        public async Task SaveAgnosticAsync(string key, string value, string ambientTenantId)
        {
            using var tenant = UseTenant(ambientTenantId);
            using var grant = SharedTenantWriteScope.Enter<SerializedKeyValuePair>();
            await Store.SaveAsync(Pair(key, value, Tenant.AgnosticTenantId), CancellationToken.None);
        }

        public async Task SeedNullTenantAsync(string key, string value)
        {
            var factory = _services.GetRequiredService<IDbContextFactory<RuntimeElsaDbContext>>();
            await using var dbContext = await factory.CreateDbContextAsync();
            var table = await FindKeyValueTableAsync(dbContext);
            var connection = dbContext.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync();

            await using var command = connection.CreateCommand();
            command.CommandText = $"""INSERT INTO "{table}" ("Id", "SerializedValue", "TenantId") VALUES ($id, $value, NULL)""";
            var id = command.CreateParameter();
            id.ParameterName = "$id";
            id.Value = key;
            var storedValue = command.CreateParameter();
            storedValue.ParameterName = "$value";
            storedValue.Value = value;
            command.Parameters.Add(id);
            command.Parameters.Add(storedValue);
            await command.ExecuteNonQueryAsync();
        }

        public async Task<SerializedKeyValuePair?> FindIgnoringFiltersAsync(string key)
        {
            var factory = _services.GetRequiredService<IDbContextFactory<RuntimeElsaDbContext>>();
            await using var dbContext = await factory.CreateDbContextAsync();
            return await dbContext.KeyValuePairs.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == key);
        }

        public async ValueTask DisposeAsync()
        {
            _scope.Dispose();
            await _services.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (File.Exists(_databasePath))
                File.Delete(_databasePath);
        }

        private static async Task<string> FindKeyValueTableAsync(RuntimeElsaDbContext dbContext)
        {
            var connection = dbContext.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync();

            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE '%KeyValuePairs' ORDER BY length(name) DESC LIMIT 1";
            var name = (string?)await command.ExecuteScalarAsync();
            return name ?? throw new InvalidOperationException("KeyValuePairs table was not created.");
        }

        /// <summary>
        /// Keeps tenancy-on and tenancy-off models from sharing one cache entry in this process.
        /// The filter still reads the current context; the extra key is only a separator.
        /// </summary>
        private sealed class TenancyModelCacheKeyFactory : IModelCacheKeyFactory
        {
            public object Create(DbContext context, bool designTime) =>
                (context.GetType(), designTime, context is ElsaDbContextBase elsa && elsa.IsTenantFilteringEnabled);
        }
    }
}
