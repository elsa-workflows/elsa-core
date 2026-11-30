using Elsa.Identity.Contracts;
using Elsa.Identity.Options;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Identity.HostedServices;

/// <summary>
/// Reports, at startup, an instance nobody can sign in to: an empty user store with no bootstrap configured.
/// </summary>
/// <remarks>
/// Bootstrapping the first identity is a chicken-and-egg problem — every management endpoint requires a
/// permission, which requires a role, which requires a user. Elsa answers it declaratively: configure
/// <see cref="DefaultAdminUserOptions"/> to seed an admin, or <see cref="AdminApiKeyOptions"/> to accept an
/// out-of-band key. Both work in a deployed environment, and both attach an identity to whatever the caller
/// then does. A host can also sign in without either of those and without a row in the user store:
/// configuration-backed users (<see cref="UsersOptions"/>, the elsa-server template's <c>Identity:Users</c>)
/// and an explicitly configured admin user provider (<see cref="AdminUserProviderOptions"/>, the server
/// host's <c>Identity:AdminUser</c> user name and password). Those count as bootstrap too.
///
/// This replaces the localhost permission grant that used to ride on the SecurityRoot policy. That grant
/// trusted network position, which is exactly the signal that stops meaning anything behind a reverse proxy,
/// inside a container, or across a port-forward — and it granted unauthenticated access, so the bootstrap
/// action had no identity to audit. What it did offer was a hint that something needed configuring; without
/// it, an unconfigured instance would answer every request with 403 and no explanation. This says so instead.
/// </remarks>
[UsedImplicitly]
public class IdentityBootstrapDiagnostic(
    IServiceScopeFactory scopeFactory,
    IOptions<DefaultAdminUserOptions> adminUserOptions,
    IOptions<AdminApiKeyOptions> adminApiKeyOptions,
    ILogger<IdentityBootstrapDiagnostic> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var admin = adminUserOptions.Value;
        var adminUserConfigured = !string.IsNullOrWhiteSpace(admin.AdminUserName) && !string.IsNullOrWhiteSpace(admin.AdminPassword);
        var apiKeyConfigured = !string.IsNullOrWhiteSpace(adminApiKeyOptions.Value.ApiKey);

        if (adminUserConfigured || apiKeyConfigured)
            return;

        try
        {
            using var scope = scopeFactory.CreateScope();
            var services = scope.ServiceProvider;

            // These identities are not written to the store. The configuration-based provider reads
            // UsersOptions (the elsa-server template binds Identity:Users there) and AdminUserProvider reads
            // AdminUserProviderOptions (the server host binds Identity:AdminUser there). An empty store is
            // then expected, so it must not be reported as a missing bootstrap.
            if (HasConfigurationIdentity(services))
                return;

            var userStore = services.GetRequiredService<IUserStore>();

            if ((await userStore.FindManyAsync(new(), cancellationToken)).Any())
                return;

            logger.LogError(
                "No users exist and no identity bootstrap is configured, so unless users come from another " +
                "provider nothing can sign in: anonymous requests to permission-protected management endpoints " +
                "get 401, and authenticated callers without the required permission get 403. Configure one of: " +
                "(1) a seeded administrator via UseDefaultAdmin(...) in code-first hosts or the DefaultAdminUser " +
                "shell feature in shell-based hosts, which creates the admin role and user when each tenant is " +
                "activated and is idempotent; or (2) an admin API key via UseAdminApiKey(...) in code-first " +
                "hosts or the AdminApiKey setting on the DefaultAuthentication shell feature in shell-based " +
                "hosts. Both work in a deployed environment.");
        }
        catch (Exception e)
        {
            // A store that cannot be read yet is not this check's problem to report; it will surface on its
            // own. Never let a diagnostic take the host down.
            logger.LogDebug(e, "Could not determine whether the user store is empty; skipping the bootstrap check.");
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// True when someone can sign in from configuration rather than from <see cref="IUserStore"/>.
    /// </summary>
    private static bool HasConfigurationIdentity(IServiceProvider services)
    {
        var users = services.GetService<IOptions<UsersOptions>>()?.Value.Users;
        if (users?.Any(static user => !string.IsNullOrWhiteSpace(user.Name)) == true)
            return true;

        var adminProvider = services.GetService<IOptions<AdminUserProviderOptions>>()?.Value;
        return adminProvider != null
            && !string.IsNullOrWhiteSpace(adminProvider.UserName)
            && !string.IsNullOrWhiteSpace(adminProvider.Password);
    }
}
