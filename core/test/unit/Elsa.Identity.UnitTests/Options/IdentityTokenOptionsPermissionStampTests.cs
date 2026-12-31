using System.Security.Claims;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Identity.Constants;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using Elsa.Identity.Services;
using Elsa.Testing.Shared.Multitenancy;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using NSubstitute;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Elsa.Identity.UnitTests.Options;

public class IdentityTokenOptionsPermissionStampTests
{
    [Fact]
    public async Task AccessTokenSchemeRejectsAStalePermissionStampWhenEnabled()
    {
        // Arrange
        var result = await ValidateAsync(stampEnabled: true, presentedStamp: "stale", currentStamp: "current");

        // Act / Assert
        Assert.NotNull(result.Failure);
        Assert.Equal("The token's permissions are no longer current.", result.Failure.Message);
    }

    [Fact]
    public async Task AccessTokenSchemeAcceptsAMatchingPermissionStampWhenEnabled()
    {
        // Arrange / Act
        var result = await ValidateAsync(stampEnabled: true, presentedStamp: "current", currentStamp: "current");

        // Assert
        Assert.Null(result.Failure);
    }

    [Fact]
    public async Task AccessTokenSchemeIgnoresTheStampWhenDisabled()
    {
        // Arrange / Act
        var result = await ValidateAsync(stampEnabled: false, presentedStamp: "stale", currentStamp: "current");

        // Assert
        Assert.Null(result.Failure);
    }

    [Fact]
    public async Task RefreshTokenSchemeDoesNotCheckThePermissionStamp()
    {
        // Arrange / Act
        var result = await ValidateAsync(stampEnabled: true, presentedStamp: "stale", currentStamp: "current", tokenUse: TokenUse.Refresh);

        // Assert
        Assert.Null(result.Failure);
    }

    private static async Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> ValidateAsync(
        bool stampEnabled,
        string presentedStamp,
        string currentStamp,
        string tokenUse = TokenUse.Access)
    {
        var user = new User { Id = "user-1", Name = "alice" };
        var userProvider = Substitute.For<IUserProvider>();
        var calculator = Substitute.For<IPermissionStampCalculator>();
        userProvider.FindAsync(Arg.Is<UserFilter>(x => x.Id == user.Id), Arg.Any<CancellationToken>()).Returns(user);
        calculator.ComputeAsync(user, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(currentStamp));

        var services = new ServiceCollection();
        services.AddSingleton(userProvider);
        services.AddSingleton(calculator);
        services.AddSingleton<IMemoryCache>(new MemoryCache(new MemoryCacheOptions()));
        services.AddSingleton<ITenantAccessor>(new TestTenantAccessor());
        services.AddSingleton<IOptions<PermissionStampOptions>>(MsOptions.Create(new PermissionStampOptions { IsEnabled = stampEnabled }));
        services.AddScoped<PermissionStampValidator>();
        services.AddSingleton(new SessionRevoker(
            new MemoryRevokedSessionStore(new MemoryStore<RevokedSession>()),
            new MutableSystemClock(),
            MsOptions.Create(new IdentityTokenOptions())));
        var provider = services.BuildServiceProvider();

        var identityOptions = new IdentityTokenOptions { SigningKey = IdentityTokenTestConstants.SigningKey };
        var jwtBearerOptions = new JwtBearerOptions();
        identityOptions.ConfigureJwtBearerOptions(jwtBearerOptions, tokenUse);

        return await IdentityTokenOptionsTokenUseTests.ValidateTokenUseAsync(
            jwtBearerOptions,
            tokenUse,
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id),
                new Claim(PermissionStampCalculator.ClaimType, presentedStamp)
            ],
            provider);
    }
}
