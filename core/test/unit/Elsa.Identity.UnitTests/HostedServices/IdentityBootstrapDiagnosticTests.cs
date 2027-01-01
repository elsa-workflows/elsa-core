using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.HostedServices;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using Elsa.Identity.Providers;
using Elsa.Identity.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OptionsFactory = Microsoft.Extensions.Options.Options;

namespace Elsa.Identity.UnitTests.HostedServices;

public class IdentityBootstrapDiagnosticTests
{
    [Fact]
    public async Task ReportsAnInstanceNobodyCanSignInTo()
    {
        var logger = await StartAsync();

        var error = Assert.Single(logger.Entries, x => x.Level == LogLevel.Error);
        Assert.Contains("UseDefaultAdmin", error.Message);
        Assert.Contains("UseAdminApiKey", error.Message);
    }

    [Fact]
    public async Task StaysQuietWhenAnAdministratorIsSeeded()
    {
        var logger = await StartAsync(adminUserName: "admin", adminPassword: "secret");

        Assert.DoesNotContain(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Fact]
    public async Task StaysQuietWhenAnAdminApiKeyIsConfigured()
    {
        var logger = await StartAsync(apiKey: "an-api-key");

        Assert.DoesNotContain(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Fact]
    public async Task StaysQuietWhenUsersAlreadyExist()
    {
        // The check is about an unusable instance, not about how it was bootstrapped: once anyone can sign in,
        // an operator who configured nothing declaratively is making a deliberate choice.
        var logger = await StartAsync(existingUser: new() { Id = "1", Name = "someone" });

        Assert.DoesNotContain(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Fact]
    public async Task SurvivesAStoreItCannotRead()
    {
        // The whole point of the broad catch: a store that cannot be read yet -- an unmigrated database, a
        // connection that is not up -- must not be the reason the host fails to start. That failure surfaces
        // on its own the moment a real request touches the store.
        var logger = await StartAsync(storeFailure: new InvalidDataException("the database is not migrated"));

        Assert.DoesNotContain(logger.Entries, x => x.Level == LogLevel.Error);
        Assert.Single(logger.Entries, x => x.Level == LogLevel.Debug);
    }

    [Fact]
    public async Task StaysQuietWhenTheConfigurationProviderCanSignInAUser()
    {
        // The elsa-server template binds Identity:Users onto the configuration-based provider. Those users
        // are never written to the store, and local sign-in needs a name plus a password hash and salt.
        var logger = await StartAsync(
            configuredUsers: [SignInUser()],
            storeFailure: new InvalidDataException("the store is not the source of these users"));

        Assert.Empty(logger.Entries);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("hash", null)]
    [InlineData(null, "salt")]
    [InlineData("  ", "salt")]
    [InlineData("hash", "  ")]
    public async Task ReportsWhenAConfigurationUserHasNoLocalCredentials(string? hashedPassword, string? hashedPasswordSalt)
    {
        // A name alone is not enough: the credentials validator rejects a missing password hash or salt.
        var logger = await StartAsync(configuredUsers:
        [
            new()
            {
                Id = "1",
                Name = "admin",
                HashedPassword = hashedPassword,
                HashedPasswordSalt = hashedPasswordSalt
            }
        ]);

        Assert.Single(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ReportsWhenOnlyALaterDuplicateCanSignIn()
    {
        // Same-rank duplicates keep configuration order: both entries are tenant-owned, so the later
        // duplicate with credentials is never used for login and must not suppress the empty-store error.
        var later = SignInUser();
        later.Id = "2";
        var logger = await StartAsync(configuredUsers:
        [
            new() { Id = "1", Name = "admin" },
            later
        ]);

        Assert.Single(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Fact]
    public async Task StaysQuietWhenALaterTenantOwnedDuplicateCanSignIn()
    {
        // A tenant-owned user wins over a tenant-agnostic user with the same name, even when the
        // agnostic entry is listed first.
        var later = SignInUser();
        later.Id = "2";
        var logger = await StartAsync(configuredUsers:
        [
            new() { Id = "1", Name = "admin", TenantId = Tenant.AgnosticTenantId },
            later
        ]);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task ReportsWhenALaterTenantOwnedDuplicateWithoutCredentialsIsSelected()
    {
        // The tenant-owned entry is the one login would select, even when an earlier agnostic entry
        // could sign in.
        var agnostic = SignInUser();
        agnostic.TenantId = Tenant.AgnosticTenantId;
        var logger = await StartAsync(configuredUsers:
        [
            agnostic,
            new() { Id = "2", Name = "admin" }
        ]);

        Assert.Single(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Fact]
    public async Task StaysQuietWhenTheFirstOfADuplicateNameCanSignIn()
    {
        var logger = await StartAsync(configuredUsers:
        [
            SignInUser(),
            new() { Id = "2", Name = "admin" }
        ]);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task StaysQuietWhenADifferentConfiguredNameCanSignIn()
    {
        var alice = SignInUser();
        alice.Id = "2";
        alice.Name = "alice";
        var logger = await StartAsync(configuredUsers:
        [
            new() { Id = "1", Name = "admin" },
            alice
        ]);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task ReportsWhenConfigurationUsersAreNotTheActiveProvider()
    {
        // UseStoreBasedUserProvider() leaves UsersOptions populated but signs in from the store only.
        var logger = await StartAsync(configuredUsers: [SignInUser()], storeBasedUserProvider: true);

        Assert.Single(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Fact]
    public async Task StaysQuietWhenAnAdminUserProviderIsConfigured()
    {
        // The server host binds Identity:AdminUser (user name and password) and signs in through that
        // provider while the store stays empty.
        var logger = await StartAsync(
            adminProviderUserName: "admin",
            adminProviderPassword: "password",
            storeFailure: new InvalidDataException("the store is not the source of this user"));

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task ReportsWhenTheAdminUserProviderIsNotTheActiveProvider()
    {
        // Configuring the admin user and then selecting the store provider leaves the options set.
        var logger = await StartAsync(
            adminProviderUserName: "admin",
            adminProviderPassword: "password",
            storeBasedUserProvider: true);

        Assert.Single(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ReportsWhenRegisteredIdentityOptionsAreEmpty()
    {
        // Identity registers both options even when nothing is configured. An empty registration is not a user.
        var logger = await StartAsync(registerEmptyIdentityOptions: true);

        var error = Assert.Single(logger.Entries, x => x.Level == LogLevel.Error);
        Assert.Contains("UseDefaultAdmin", error.Message);
        Assert.Contains("UseAdminApiKey", error.Message);
    }

    [Fact]
    public async Task ReportsWhenConfigurationUsersHaveNoName()
    {
        var user = SignInUser();
        user.Name = "  ";
        var logger = await StartAsync(configuredUsers: [user]);

        Assert.Single(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Theory]
    [InlineData("", "password")]
    [InlineData("admin", "")]
    [InlineData("  ", "password")]
    [InlineData("admin", "  ")]
    public async Task ReportsWhenTheAdminUserProviderCannotSignIn(string userName, string password)
    {
        var logger = await StartAsync(adminProviderUserName: userName, adminProviderPassword: password);

        Assert.Single(logger.Entries, x => x.Level == LogLevel.Error);
    }

    private static async Task<CapturingLogger<IdentityBootstrapDiagnostic>> StartAsync(
        string adminUserName = "",
        string adminPassword = "",
        string apiKey = "",
        User? existingUser = null,
        Exception? storeFailure = null,
        ICollection<User>? configuredUsers = null,
        string? adminProviderUserName = null,
        string? adminProviderPassword = null,
        bool registerEmptyIdentityOptions = false,
        bool storeBasedUserProvider = false)
    {
        var services = new ServiceCollection();
        var userStore = new StubUserStore(existingUser, storeFailure);
        services.AddSingleton<IUserStore>(userStore);

        IOptions<UsersOptions>? usersOptions = null;
        if (registerEmptyIdentityOptions || configuredUsers != null)
        {
            usersOptions = OptionsFactory.Create(new UsersOptions { Users = configuredUsers ?? [] });
            services.AddSingleton(usersOptions);
        }

        IOptions<AdminUserProviderOptions>? adminUserProviderOptions = null;
        if (registerEmptyIdentityOptions || adminProviderUserName != null || adminProviderPassword != null)
        {
            adminUserProviderOptions = OptionsFactory.Create(new AdminUserProviderOptions
            {
                UserName = adminProviderUserName ?? "",
                Password = adminProviderPassword ?? ""
            });
            services.AddSingleton(adminUserProviderOptions);
        }

        if (storeBasedUserProvider)
            services.AddSingleton<IUserProvider>(new StoreBasedUserProvider(userStore));
        else if (usersOptions != null && configuredUsers != null)
            services.AddSingleton<IUserProvider>(new ConfigurationBasedUserProvider(usersOptions));
        else if (adminUserProviderOptions != null && (adminProviderUserName != null || adminProviderPassword != null))
            services.AddSingleton<IUserProvider>(new AdminUserProvider(new DefaultSecretHasher(), adminUserProviderOptions));

        var logger = new CapturingLogger<IdentityBootstrapDiagnostic>();

        await using var serviceProvider = services.BuildServiceProvider();

        var diagnostic = new IdentityBootstrapDiagnostic(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            OptionsFactory.Create(new DefaultAdminUserOptions { AdminUserName = adminUserName, AdminPassword = adminPassword }),
            OptionsFactory.Create(new AdminApiKeyOptions { ApiKey = apiKey }),
            logger);

        await diagnostic.StartAsync(default);
        return logger;
    }

    private static User SignInUser() => new()
    {
        Id = "1",
        Name = "admin",
        HashedPassword = "hash",
        HashedPasswordSalt = "salt"
    };

    private sealed class StubUserStore(User? user, Exception? failure = null) : IUserStore
    {
        public Task SaveAsync(User user, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(UserFilter filter, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IEnumerable<User>> FindManyAsync(UserFilter filter, CancellationToken cancellationToken = default) =>
            failure is not null ? Task.FromException<IEnumerable<User>>(failure) : Task.FromResult<IEnumerable<User>>(user is null ? [] : [user]);

        public Task<User?> FindAsync(UserFilter filter, CancellationToken cancellationToken = default) => Task.FromResult(user);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(new(logLevel, formatter(state, exception)));
    }

    private sealed record LogEntry(LogLevel Level, string Message);

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}
