using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Providers;
using Elsa.Identity.Services;
using Elsa.Persistence.EFCore;
using Elsa.Persistence.EFCore.EntityHandlers;
using Elsa.Persistence.EFCore.Extensions;
using Elsa.Persistence.EFCore.Modules.Identity;
using Elsa.Persistence.EFCore.Sqlite;
using Elsa.Tenants.Options;
using Elsa.Testing.Shared.Multitenancy;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.ExternalAuthentication.IntegrationTests.Identity;

public sealed class EfCoreUserPasswordLoginSameNameTests : IAsyncLifetime
{
    private readonly string _databasePath = Path.Join(Path.GetTempPath(), $"elsa-identity-login-same-name-{Guid.NewGuid():N}.db");
    private readonly TestTenantAccessor _tenantAccessor = new();
    private ServiceProvider? _services;
    private IServiceScope? _scope;
    private IUserStore _userStore = null!;

    public async Task InitializeAsync()
    {
        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ITenantAccessor>(_tenantAccessor)
            .Configure<TenantsOptions>(options => options.IsEnabled = true)
            .AddScoped<IEntitySavingHandler, ApplyTenantId>()
            .AddScoped<IEntityModelCreatingHandler, SetTenantIdFilter>()
            .AddSqliteEntityModelCreatingHandlers()
            .AddDbContextFactory<IdentityElsaDbContext>((_, builder) =>
                builder.UseElsaSqlite(typeof(IdentityDbContextFactory).Assembly, $"Data Source={_databasePath};Default Timeout=30"))
            .Decorate<IDbContextFactory<IdentityElsaDbContext>, TenantAwareDbContextFactory<IdentityElsaDbContext>>()
            .AddScoped<EntityStore<IdentityElsaDbContext, User>>()
            .AddScoped<EFCoreUserStore>()
            .BuildServiceProvider();

        await using (var dbContext = await _services.GetRequiredService<IDbContextFactory<IdentityElsaDbContext>>().CreateDbContextAsync())
        {
            await dbContext.Database.MigrateAsync();
        }

        _scope = _services.CreateScope();
        _userStore = _scope.ServiceProvider.GetRequiredService<EFCoreUserStore>();
    }

    public async Task DisposeAsync()
    {
        _scope?.Dispose();

        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        SqliteConnection.ClearAllPools();
        File.Delete(_databasePath);
    }

    [Fact]
    public async Task PasswordLoginPrefersTheTenantOwnedUserOverATenantAgnosticUserWithTheSameName()
    {
        // Arrange
        var hasher = new DefaultSecretHasher();
        using (SharedTenantWriteScope.Enter<User>())
        {
            await _userStore.SaveAsync(UserWithPassword("a-shared", "alice", Tenant.AgnosticTenantId, "shared-password", hasher));
        }

        using (_tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "Tenant A" }))
        {
            await _userStore.SaveAsync(UserWithPassword("z-tenant", "alice", "tenant-a", "tenant-password", hasher));
        }

        var seeded = (await _userStore.FindManyAsync(new UserFilter
        {
            Name = "alice",
            TenantAgnostic = true
        })).ToList();
        Assert.Contains(seeded, user => user.Id == "a-shared");
        Assert.Contains(seeded, user => user.Id == "z-tenant");

        var validator = new DefaultUserCredentialsValidator(new StoreBasedUserProvider(_userStore), hasher);

        // Act
        User? loggedIn;
        using (_tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "Tenant A" }))
        {
            loggedIn = await validator.ValidateAsync("alice", "tenant-password");
        }

        // Assert
        Assert.NotNull(loggedIn);
        Assert.Equal("z-tenant", loggedIn.Id);
        Assert.Equal("tenant-a", loggedIn.TenantId);
    }

    private static User UserWithPassword(string id, string name, string? tenantId, string password, ISecretHasher hasher)
    {
        var hashed = hasher.HashSecret(password);
        return new User
        {
            Id = id,
            Name = name,
            TenantId = tenantId,
            HashedPassword = hashed.EncodeSecret(),
            HashedPasswordSalt = hashed.EncodeSalt()
        };
    }
}
