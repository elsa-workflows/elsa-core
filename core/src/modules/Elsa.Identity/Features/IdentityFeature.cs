using AspNetCore.Authentication.ApiKey;
using Elsa.Common.Features;
using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Features.Abstractions;
using Elsa.Features.Attributes;
using Elsa.Features.Services;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Extensions;
using Elsa.Identity.Multitenancy;
using Elsa.Identity.HostedServices;
using Elsa.Identity.Options;
using Elsa.Identity.Providers;
using Elsa.Identity.Services;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Elsa.Identity.Features;

/// <summary>
/// Provides identity feature to authenticate &amp; authorize API requests.
/// </summary>
[DependsOn(typeof(SystemClockFeature))]
[PublicAPI]
public class IdentityFeature : FeatureBase
{
    /// <inheritdoc />
    public IdentityFeature(IModule module) : base(module)
    {
    }

    /// <summary>
    /// Gets or sets the <see cref="IdentityTokenOptions"/>.
    /// </summary>
    public Action<IdentityTokenOptions> TokenOptions { get; set; } = _ => { };

    /// <summary>
    /// Gets or sets the <see cref="ApiKeyOptions"/>.
    /// </summary>
    public Action<ApiKeyOptions> ApiKeyOptions { get; set; } = options =>
    {
        options.Realm = "Elsa Workflows";
        options.KeyName = "ApiKey";
    };

    /// <summary>
    /// A delegate that configures the <see cref="UsersOptions"/>.
    /// </summary>
    public Action<UsersOptions> UsersOptions { get; set; } = _ => { };

    /// <summary>
    /// A delegate that configures the <see cref="ApplicationsOptions"/>.
    /// </summary>
    public Action<ApplicationsOptions> ApplicationsOptions { get; set; } = _ => { };

    /// <summary>
    /// A delegate that configures the <see cref="RolesOptions"/>.
    /// </summary>
    public Action<RolesOptions> RolesOptions { get; set; } = _ => { };

    /// <summary>
    /// A delegate that creates an instance of an implementation of <see cref="IUserStore"/>.
    /// </summary>
    public Func<IServiceProvider, IUserStore> UserStore { get; set; } = sp => sp.GetRequiredService<MemoryUserStore>();

    /// <summary>
    /// A delegate that creates an instance of an implementation of <see cref="IApplicationStore"/>.
    /// </summary>
    public Func<IServiceProvider, IApplicationStore> ApplicationStore { get; set; } = sp => sp.GetRequiredService<MemoryApplicationStore>();

    /// <summary>
    /// A delegate that creates an instance of an implementation of <see cref="IRoleStore"/>.
    /// </summary>
    public Func<IServiceProvider, IRoleStore> RoleStore { get; set; } = sp => sp.GetRequiredService<MemoryRoleStore>();

    /// <summary>
    /// A delegate that creates an instance of an implementation of <see cref="IRevokedSessionStore"/>.
    /// </summary>
    public Func<IServiceProvider, IRevokedSessionStore> RevokedSessionStore { get; set; } = sp => sp.GetRequiredService<MemoryRevokedSessionStore>();

    /// <summary>
    /// A delegate that creates an instance of an implementation of <see cref="IUserProvider"/>.
    /// </summary>
    public Func<IServiceProvider, IUserProvider> UserProvider { get; set; } = sp => sp.GetRequiredService<StoreBasedUserProvider>();

    /// <summary>
    /// A delegate that creates an instance of an implementation of <see cref="IApplicationProvider"/>.
    /// </summary>
    public Func<IServiceProvider, IApplicationProvider> ApplicationProvider { get; set; } = sp => sp.GetRequiredService<StoreBasedApplicationProvider>();

    /// <summary>
    /// A delegate that creates an instance of an implementation of <see cref="IRoleProvider"/>.
    /// </summary>
    public Func<IServiceProvider, IRoleProvider> RoleProvider { get; set; } = sp => sp.GetRequiredService<StoreBasedRoleProvider>();

    /// <summary>
    /// Configures the feature to use <see cref="ConfigurationBasedUserProvider"/>.
    /// </summary>
    public void UseStoreBasedUserProvider() => UserProvider = sp => sp.GetRequiredService<StoreBasedUserProvider>();

    /// <summary>
    /// Configures the feature to use <see cref="ConfigurationBasedUserProvider"/>.
    /// </summary>
    public void UseConfigurationBasedUserProvider(Action<UsersOptions> configure)
    {
        UserProvider = sp => sp.GetRequiredService<ConfigurationBasedUserProvider>();
        UsersOptions += configure;
    }

    /// <summary>
    /// Configures the feature to use <see cref="AdminUserProvider"/>. The provider denies all users unless configured.
    /// </summary>
    public void UseAdminUserProvider()
    {
        UserProvider = sp => sp.GetRequiredService<AdminUserProvider>();
        RoleProvider = sp => sp.GetRequiredService<AdminRoleProvider>();
    }

    /// <summary>
    /// Configures the feature to use <see cref="AdminUserProvider"/> with an explicit admin user.
    /// </summary>
    public void UseAdminUserProvider(Action<AdminUserProviderOptions> configure)
    {
        UseAdminUserProvider();
        Services.Configure(configure);
    }

    /// <summary>
    /// Configures the feature to use the development admin user. Do not use in production.
    /// </summary>
    public void UseDevelopmentAdminUserProvider() => UseAdminUserProvider(options =>
    {
        options.UserName = "admin";
        options.Password = "password";
    });

    /// <summary>
    /// Configures the feature to use <see cref="StoreBasedApplicationProvider"/>.
    /// </summary>
    public void UseStoreBasedApplicationProvider() => ApplicationProvider = sp => sp.GetRequiredService<StoreBasedApplicationProvider>();

    /// <summary>
    /// Configures the feature to use <see cref="ConfigurationBasedApplicationProvider"/>.
    /// </summary>
    public void UseConfigurationBasedApplicationProvider(Action<ApplicationsOptions> configure)
    {
        ApplicationProvider = sp => sp.GetRequiredService<ConfigurationBasedApplicationProvider>();
        ApplicationsOptions += configure;
    }

    /// <summary>
    /// Configures the feature to use <see cref="StoreBasedRoleProvider"/>.
    /// </summary>
    public void UseStoreBasedRoleProvider() => RoleProvider = sp => sp.GetRequiredService<StoreBasedRoleProvider>();

    /// <summary>
    /// Configures the feature to use <see cref="ConfigurationBasedRoleProvider"/>.
    /// </summary>
    public void UseConfigurationBasedRoleProvider(Action<RolesOptions> configure)
    {
        RoleProvider = sp => sp.GetRequiredService<ConfigurationBasedRoleProvider>();
        RolesOptions += configure;
    }

    /// <inheritdoc />
    public override void Configure()
    {
        Module.AddFastEndpointsAssembly(GetType());
    }

    /// <inheritdoc />
    public override void Apply()
    {
        Services.Configure(TokenOptions);
        Services.Configure(ApiKeyDefaults.AuthenticationScheme, ApiKeyOptions);
        Services.Configure<AdminUserProviderOptions>(_ => { });
        Services.Configure(UsersOptions);
        Services.Configure(ApplicationsOptions);
        Services.Configure(RolesOptions);

        // The identity stores are tenant-scoped, so a host that never enables multitenancy still needs an
        // accessor. TryAdd leaves an existing registration -- notably MultitenancyFeature's -- untouched.
        Services.TryAddSingleton<ITenantAccessor, DefaultTenantAccessor>();
        Services.AddLocalPasswordAttemptLimiter();
        Services.AddMemoryCache();
        Services.AddOptions<PermissionStampOptions>()
            .Configure<IServiceProvider>((stampOptions, services) =>
                services.GetService<IConfiguration>()?.GetSection("Identity:PermissionStamp").Bind(stampOptions));
        Services.AddHostedService<StoredPermissionValidator>();
        Services.AddHostedService<IdentityBootstrapDiagnostic>();

        // Memory stores.
        Services
            .AddMemoryStore<User, MemoryUserStore>()
            .AddMemoryStore<Application, MemoryApplicationStore>()
            .AddMemoryStore<Role, MemoryRoleStore>()
            .AddMemoryStore<RevokedSession, MemoryRevokedSessionStore>();

        // User providers.
        Services
            .AddScoped<AdminUserProvider>()
            .AddScoped<StoreBasedUserProvider>()
            .AddScoped<ConfigurationBasedUserProvider>();

        // Application providers.
        Services
            .AddScoped<StoreBasedApplicationProvider>()
            .AddScoped<ConfigurationBasedApplicationProvider>();

        // Role providers.
        Services
            .AddScoped<AdminRoleProvider>()
            .AddScoped<StoreBasedRoleProvider>()
            .AddScoped<ConfigurationBasedRoleProvider>();

        // Tenant resolution strategies.
        Services
            .AddScoped<ITenantResolver, ClaimsTenantResolver>()
            .AddScoped<ITenantResolver, CurrentUserTenantResolver>();

        // Services.
        Services
            .AddScoped(UserStore)
            .AddScoped(ApplicationStore)
            .AddScoped(RoleStore)
            .AddScoped(RevokedSessionStore)
            .AddScoped(UserProvider)
            .AddScoped(ApplicationProvider)
            .AddScoped(RoleProvider)
            .AddScoped<IUserManager, UserManager>()
            .AddScoped<IRoleManager, RoleManager>()
            .AddScoped<IRoleAuthorizationService, RoleAuthorizationService>()
            .AddScoped<RoleSecurityNotifier>()
            .AddScoped<IPermissionStampCalculator, PermissionStampCalculator>()
            .AddScoped(sp => ActivatorUtilities.CreateInstance<PermissionStampValidator>(sp))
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
    }
}
