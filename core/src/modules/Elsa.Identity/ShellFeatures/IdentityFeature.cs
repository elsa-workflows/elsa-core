using AspNetCore.Authentication.ApiKey;
using CShells.Configuration;
using CShells.FastEndpoints.Features;
using CShells.Features;
using Elsa.Common.Multitenancy;
using Elsa.Common.ShellFeatures;
using Elsa.Extensions;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Extensions;
using Elsa.Identity.Multitenancy;
using Elsa.Identity.Options;
using Elsa.Identity.Providers;
using Elsa.Identity.Services;
using Elsa.Platform.PackageManifest.Generator.Hints;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Elsa.Identity.ShellFeatures;

/// <summary>
/// Provides identity feature to authenticate &amp; authorize API requests.
/// </summary>
[ManifestFeatureCategory("Identity")]
[ManifestFeatureCategory("Security")]
[ShellFeature(
    DisplayName = "Identity",
    Description = "Provides identity management, authentication and authorization capabilities",
    DependsOn = [typeof(SystemClockFeature)])]
[UsedImplicitly]
public class IdentityFeature : IFastEndpointsShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddOptions<IdentityTokenOptions>().Configure<ShellConfiguration>((options, config) => config.GetSection("Identity").Bind(options));
        services.Configure<ApiKeyOptions>(ApiKeyDefaults.AuthenticationScheme, options =>
        {
            options.Realm = "Elsa Workflows";
            options.KeyName = "ApiKey";
        });
        services.Configure<AdminUserProviderOptions>(_ => { });
        services.Configure<UsersOptions>(_ => { });
        services.Configure<ApplicationsOptions>(_ => { });
        services.Configure<RolesOptions>(_ => { });

        // The identity stores are tenant-scoped, so a host that never enables multitenancy still needs an
        // accessor. TryAdd leaves an existing registration -- notably MultitenancyFeature's -- untouched.
        services.TryAddSingleton<ITenantAccessor, DefaultTenantAccessor>();
        services.AddLocalPasswordAttemptLimiter();
        services.AddOptions<LocalPasswordAttemptOptions>().Configure<ShellConfiguration>((options, config) => config.GetSection("Identity:LocalPasswordAttempts").Bind(options));
        services.AddHostedService<HostedServices.StoredPermissionValidator>();
        services.AddHostedService<HostedServices.IdentityBootstrapDiagnostic>();
        services.AddScoped<Services.RoleSecurityNotifier>();
        services.AddMemoryCache();
        services.AddOptions<PermissionStampOptions>()
            .Configure<IServiceProvider>((stampOptions, serviceProvider) =>
                serviceProvider.GetService<ShellConfiguration>()?.GetSection("Identity:PermissionStamp").Bind(stampOptions));
        services.AddScoped<Services.IPermissionStampCalculator, Services.PermissionStampCalculator>();
        services.AddScoped(sp => ActivatorUtilities.CreateInstance<Services.PermissionStampValidator>(sp));

        // Memory stores.
        services
            .AddMemoryStore<User, MemoryUserStore>()
            .AddMemoryStore<Application, MemoryApplicationStore>()
            .AddMemoryStore<Role, MemoryRoleStore>()
            .AddMemoryStore<RevokedSession, MemoryRevokedSessionStore>();

        // User providers.
        services
            .AddScoped<AdminUserProvider>()
            .AddScoped<StoreBasedUserProvider>()
            .AddScoped<ConfigurationBasedUserProvider>();

        // Application providers.
        services
            .AddScoped<StoreBasedApplicationProvider>()
            .AddScoped<ConfigurationBasedApplicationProvider>();

        // Role providers.
        services
            .AddScoped<AdminRoleProvider>()
            .AddScoped<StoreBasedRoleProvider>()
            .AddScoped<ConfigurationBasedRoleProvider>();

        // Tenant resolution strategies.
        services
            .AddScoped<ITenantResolver, ClaimsTenantResolver>()
            .AddScoped<ITenantResolver, CurrentUserTenantResolver>();

        // Services.
        services
            .AddScoped<IUserManager, UserManager>()
            .AddScoped<IRoleManager, RoleManager>()
            .AddScoped<IRoleAuthorizationService, RoleAuthorizationService>()
            .AddScoped<IRoleDeletionCoordinator, RoleDeletionCoordinator>()
            .AddScoped<IUserDeletionCoordinator, UserDeletionCoordinator>()
            .AddScoped<ISecretHasher, DefaultSecretHasher>()
            .AddScoped<IElsaTokenService, DefaultElsaTokenService>()
            .AddScoped<IAccessTokenIssuer>(sp => ActivatorUtilities.CreateInstance<DefaultAccessTokenIssuer>(sp))
            .AddScoped<IIdentityRefreshTokenService, DefaultIdentityRefreshTokenService>()
            .AddScoped<SessionRevoker>()
            .AddScoped(sp => ActivatorUtilities.CreateInstance<ElsaTokenValidatedHandler>(
                sp, sp.GetRequiredService<IOptions<IdentityTokenOptions>>().Value))
            .AddScoped<IUserCredentialsValidator, DefaultUserCredentialsValidator>()
            .AddScoped<IApplicationCredentialsValidator, DefaultApplicationCredentialsValidator>()
            .AddScoped<IApiKeyGenerator>(sp => sp.GetRequiredService<DefaultApiKeyGeneratorAndParser>())
            .AddScoped<IApiKeyParser>(sp => sp.GetRequiredService<DefaultApiKeyGeneratorAndParser>())
            .AddScoped<IClientIdGenerator, DefaultClientIdGenerator>()
            .AddScoped<ISecretGenerator, DefaultSecretGenerator>()
            .AddScoped<IRandomStringGenerator, DefaultRandomStringGenerator>()
            .AddScoped<DefaultApiKeyGeneratorAndParser>()
            .AddHttpContextAccessor()
            ;

        // Overridable services.
        services
            .AddScoped<IUserStore, MemoryUserStore>()
            .AddScoped<IApplicationStore, MemoryApplicationStore>()
            .AddScoped<IRoleStore, MemoryRoleStore>()
            .AddScoped<IRevokedSessionStore, MemoryRevokedSessionStore>()
            .AddScoped<IUserProvider, StoreBasedUserProvider>()
            .AddScoped<IApplicationProvider, StoreBasedApplicationProvider>()
            .AddScoped<IRoleProvider, StoreBasedRoleProvider>();
    }
}
