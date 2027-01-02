using System.Security.Claims;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Identity.Constants;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using Elsa.Identity.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using NSubstitute;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Elsa.Identity.UnitTests.Options;

public class ElsaTokenValidatedHandlerTests
{
    [Fact]
    public async Task HostHandlerFailureDoesNotRunElsaHandler()
    {
        // Arrange
        var probes = CreateProbes(stampEnabled: true);
        var jwtBearerOptions = Configure(
            TokenUse.Access,
            new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    context.Fail("host rejected the token.");
                    return Task.CompletedTask;
                }
            });

        // Act
        var context = await InvokeAsync(jwtBearerOptions, TokenUse.Access, probes);

        // Assert
        Assert.NotNull(context.Result?.Failure);
        Assert.Equal("host rejected the token.", context.Result.Failure.Message);
        Assert.Null(context.Principal?.FindFirst(TenantPrincipalClaims.BoundTenant));
        await probes.UserProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
        await probes.RevokedSessionStore.DidNotReceive().ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WrongTokenUseDoesNotReachTenantBackfillStampOrRevocation()
    {
        // Arrange
        var probes = CreateProbes(stampEnabled: true);
        var jwtBearerOptions = Configure(TokenUse.Access);

        // Act
        var context = await InvokeAsync(jwtBearerOptions, TokenUse.Refresh, probes);

        // Assert
        Assert.NotNull(context.Result?.Failure);
        Assert.Equal("The token is not a valid access token.", context.Result.Failure.Message);
        Assert.Null(context.Principal?.FindFirst(TenantPrincipalClaims.BoundTenant));
        await probes.UserProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
        await probes.RevokedSessionStore.DidNotReceive().ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InconsistentTenantClaimsFailBeforeTheStampCheck()
    {
        // Arrange
        var probes = CreateProbes(stampEnabled: true);
        var jwtBearerOptions = Configure(TokenUse.Access);
        var tenantClaims = new[]
        {
            new Claim(CustomClaimTypes.TenantId, "tenant-a"),
            new Claim(CustomClaimTypes.TenantId, "tenant-b")
        };

        // Act
        var context = await InvokeAsync(jwtBearerOptions, TokenUse.Access, probes, tenantClaims);

        // Assert
        Assert.NotNull(context.Result?.Failure);
        Assert.Equal("The token has inconsistent tenant claims.", context.Result.Failure.Message);
        Assert.Null(context.Principal?.FindFirst(TenantPrincipalClaims.BoundTenant));
        await probes.UserProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
        await probes.RevokedSessionStore.DidNotReceive().ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StaleAccessTokenStampFailsWithoutConsultingRevocation()
    {
        // Arrange
        var probes = CreateProbes(stampEnabled: true);
        var jwtBearerOptions = Configure(TokenUse.Access);

        // Act
        var context = await InvokeAsync(jwtBearerOptions, TokenUse.Access, probes);

        // Assert
        Assert.NotNull(context.Result?.Failure);
        Assert.Equal("The token's permissions are no longer current.", context.Result.Failure.Message);
        Assert.Equal(Tenant.DefaultTenantId, context.Principal?.FindFirst(TenantPrincipalClaims.BoundTenant)?.Value);
        await probes.UserProvider.Received(1).FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
        await probes.RevokedSessionStore.DidNotReceive().ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RefreshTokenSkipsTheStampAndConsultsRevocation()
    {
        // Arrange
        var probes = CreateProbes(stampEnabled: true);
        probes.RevokedSessionStore.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        var jwtBearerOptions = Configure(TokenUse.Refresh);

        // Act
        var context = await InvokeAsync(jwtBearerOptions, TokenUse.Refresh, probes);

        // Assert
        Assert.Null(context.Result?.Failure);
        Assert.Equal(Tenant.DefaultTenantId, context.Principal?.FindFirst(TenantPrincipalClaims.BoundTenant)?.Value);
        await probes.UserProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
        await probes.RevokedSessionStore.Received(1).ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConfigureJwtBearerOptionsWorksWhenTheHandlerIsNotRegistered()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddSingleton(new SessionRevoker(
            new MemoryRevokedSessionStore(new MemoryStore<RevokedSession>()),
            new MutableSystemClock(),
            MsOptions.Create(new IdentityTokenOptions())));
        var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<ElsaTokenValidatedHandler>());

        var identityOptions = new IdentityTokenOptions
        {
            SigningKey = IdentityTokenTestConstants.SigningKey
        };
        var jwtBearerOptions = new JwtBearerOptions();
        identityOptions.ConfigureJwtBearerOptions(jwtBearerOptions, TokenUse.Access);

        // Act
        var context = await IdentityTokenOptionsTokenUseTests.InvokeOnTokenValidatedAsync(
            jwtBearerOptions,
            TokenUse.Access,
            requestServices: provider);

        // Assert
        Assert.Null(context.Result?.Failure);
        Assert.Equal(Tenant.DefaultTenantId, context.Principal?.FindFirst(TenantPrincipalClaims.BoundTenant)?.Value);
    }

    [Fact]
    public async Task ANonDiOptionsInstanceUsesItsOwnTenantIdClaimsTypeForBoundTenantBackfill()
    {
        // Arrange
        const string customClaimType = "legacy_tenant_id";
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<IdentityTokenOptions>>(MsOptions.Create(new IdentityTokenOptions
        {
            SigningKey = IdentityTokenTestConstants.SigningKey,
            TenantIdClaimsType = CustomClaimTypes.TenantId
        }));
        services.AddSingleton(new SessionRevoker(
            new MemoryRevokedSessionStore(new MemoryStore<RevokedSession>()),
            new MutableSystemClock(),
            MsOptions.Create(new IdentityTokenOptions())));
        var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<ElsaTokenValidatedHandler>());

        var identityOptions = new IdentityTokenOptions
        {
            SigningKey = IdentityTokenTestConstants.SigningKey,
            TenantIdClaimsType = customClaimType
        };
        var jwtBearerOptions = new JwtBearerOptions();
        identityOptions.ConfigureJwtBearerOptions(jwtBearerOptions, TokenUse.Access);

        // Act
        var context = await IdentityTokenOptionsTokenUseTests.InvokeOnTokenValidatedAsync(
            jwtBearerOptions,
            TokenUse.Access,
            [new Claim(customClaimType, "tenant-a")],
            provider);

        // Assert
        Assert.Null(context.Result?.Failure);
        Assert.Equal("tenant-a", context.Principal?.FindFirst(TenantPrincipalClaims.BoundTenant)?.Value);
    }

    [Fact]
    public async Task AccessTokenValidatesWhenResolvingSessionRevokerWouldThrow()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddSingleton<SessionRevoker>(_ => throw new InvalidOperationException("SessionRevoker should not be resolved for an access token."));
        var provider = services.BuildServiceProvider();
        var jwtBearerOptions = Configure(TokenUse.Access);

        // Act
        var context = await IdentityTokenOptionsTokenUseTests.InvokeOnTokenValidatedAsync(
            jwtBearerOptions,
            TokenUse.Access,
            requestServices: provider);

        // Assert
        Assert.Null(context.Result?.Failure);
        Assert.Equal(Tenant.DefaultTenantId, context.Principal?.FindFirst(TenantPrincipalClaims.BoundTenant)?.Value);
    }

    [Fact]
    public async Task RefreshTokenWithStampDisabledDoesNotResolveTheStampValidator()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<PermissionStampOptions>>(MsOptions.Create(new PermissionStampOptions { IsEnabled = false }));
        services.AddSingleton<PermissionStampValidator>(_ => throw new InvalidOperationException("PermissionStampValidator should not be resolved when the stamp is disabled."));
        services.AddSingleton(new SessionRevoker(
            new MemoryRevokedSessionStore(new MemoryStore<RevokedSession>()),
            new MutableSystemClock(),
            MsOptions.Create(new IdentityTokenOptions())));
        var provider = services.BuildServiceProvider();
        var jwtBearerOptions = Configure(TokenUse.Refresh);

        // Act
        var context = await IdentityTokenOptionsTokenUseTests.InvokeOnTokenValidatedAsync(
            jwtBearerOptions,
            TokenUse.Refresh,
            requestServices: provider);

        // Assert
        Assert.Null(context.Result?.Failure);
        Assert.Equal(Tenant.DefaultTenantId, context.Principal?.FindFirst(TenantPrincipalClaims.BoundTenant)?.Value);
    }

    private static JwtBearerOptions Configure(string requiredTokenUse, JwtBearerEvents? events = null)
    {
        var identityOptions = new IdentityTokenOptions
        {
            SigningKey = IdentityTokenTestConstants.SigningKey
        };
        var jwtBearerOptions = new JwtBearerOptions();
        if (events is not null)
        {
            jwtBearerOptions.Events = events;
        }

        identityOptions.ConfigureJwtBearerOptions(jwtBearerOptions, requiredTokenUse);
        return jwtBearerOptions;
    }

    private static Task<TokenValidatedContext> InvokeAsync(
        JwtBearerOptions jwtBearerOptions,
        string actualTokenUse,
        Probes probes,
        IEnumerable<Claim>? extraClaims = null)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, probes.User.Id),
            new(PermissionStampCalculator.ClaimType, "stale")
        };
        if (extraClaims is not null)
        {
            claims.AddRange(extraClaims);
        }

        return IdentityTokenOptionsTokenUseTests.InvokeOnTokenValidatedAsync(
            jwtBearerOptions,
            actualTokenUse,
            claims,
            probes.Services);
    }

    private static Probes CreateProbes(bool stampEnabled)
    {
        var user = new User { Id = "user-1", Name = "alice" };
        var userProvider = Substitute.For<IUserProvider>();
        var calculator = Substitute.For<IPermissionStampCalculator>();
        var revokedSessionStore = Substitute.For<IRevokedSessionStore>();
        userProvider.FindAsync(Arg.Is<UserFilter>(x => x.Id == user.Id), Arg.Any<CancellationToken>()).Returns(user);
        calculator.ComputeAsync(user, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult("current"));

        var services = new ServiceCollection();
        services.AddSingleton(userProvider);
        services.AddSingleton(calculator);
        services.AddSingleton<IMemoryCache>(new MemoryCache(new MemoryCacheOptions()));
        services.AddSingleton<IOptions<PermissionStampOptions>>(MsOptions.Create(new PermissionStampOptions { IsEnabled = stampEnabled }));
        services.AddScoped(sp => ActivatorUtilities.CreateInstance<PermissionStampValidator>(sp));
        services.AddSingleton(revokedSessionStore);
        services.AddSingleton(new SessionRevoker(
            revokedSessionStore,
            new MutableSystemClock(),
            MsOptions.Create(new IdentityTokenOptions())));
        return new Probes(user, userProvider, revokedSessionStore, services.BuildServiceProvider());
    }

    private sealed record Probes(
        User User,
        IUserProvider UserProvider,
        IRevokedSessionStore RevokedSessionStore,
        IServiceProvider Services);
}
