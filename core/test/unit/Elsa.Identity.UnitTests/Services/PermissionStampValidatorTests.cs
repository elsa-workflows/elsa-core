using System.Security.Claims;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using MsOptions = Microsoft.Extensions.Options.Options;
using Elsa.Identity.Services;
using Elsa.Testing.Shared.Multitenancy;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using NSubstitute;

namespace Elsa.Identity.UnitTests.Services;

public class PermissionStampValidatorTests
{
    private const string SharedUserName = "admin";
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";

    private readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());
    private readonly IUserProvider _userProvider = Substitute.For<IUserProvider>();
    private readonly IPermissionStampCalculator _calculator = Substitute.For<IPermissionStampCalculator>();
    private readonly IServiceProvider _services;

    public PermissionStampValidatorTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_userProvider);
        services.AddSingleton(_calculator);
        _services = services.BuildServiceProvider();
    }

    private PermissionStampValidator CreateValidator(PermissionStampOptions? stampOptions = null) =>
        new(
            _cache,
            new TestTenantAccessor(),
            _services.GetRequiredService<IServiceScopeFactory>(),
            MsOptions.Create(stampOptions ?? new PermissionStampOptions { IsEnabled = true }));

    private static ClaimsPrincipal Principal(string stamp, string? userId = "user-1", string? userName = SharedUserName)
    {
        var claims = new List<Claim>
        {
            new(PermissionStampCalculator.ClaimType, stamp)
        };

        if (userName is not null)
        {
            claims.Add(new Claim(ClaimTypes.Name, userName));
        }

        if (userId is not null)
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Sub, userId));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private void UseUser(string userId, string stamp, string? name = SharedUserName, string? tenantId = null)
    {
        var user = new User { Id = userId, Name = name ?? SharedUserName, TenantId = tenantId };

        _userProvider
            .FindAsync(Arg.Is<UserFilter>(x => x.Id == userId), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<User?>(user));
        _calculator.ComputeAsync(user, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(stamp));
    }

    private void UseNamedUser(string tenantId, string stamp, string userId)
    {
        var user = new User { Id = userId, Name = SharedUserName, TenantId = tenantId };

        _userProvider
            .FindAsync(Arg.Is<UserFilter>(x => x.Name == SharedUserName && x.TenantId == tenantId), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<User?>(user));
        _calculator.ComputeAsync(user, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(stamp));
    }

    [Fact]
    public async Task ACurrentStampIsAccepted()
    {
        // Arrange
        UseUser("user-1", "stamp-a");
        var validator = CreateValidator();

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a"), TenantA);

        // Assert
        Assert.True(accepted);
    }

    [Fact]
    public async Task AStaleStampIsRejected()
    {
        // Arrange
        UseUser("user-1", "stamp-current");
        var validator = CreateValidator();

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-stale"), TenantA);

        // Assert
        Assert.False(accepted);
    }

    [Fact]
    public async Task ATokenWithoutAStampIsAccepted()
    {
        // Arrange
        UseUser("user-1", "stamp-a");
        var validator = CreateValidator();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, SharedUserName),
                new Claim(JwtRegisteredClaimNames.Sub, "user-1")
            ],
            "test"));

        // Act
        var accepted = await validator.IsCurrentAsync(principal, TenantA);

        // Assert
        Assert.True(accepted);
        await _userProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ATokenWithoutAStampIsRejectedWhenRequireStampIsSet()
    {
        // Arrange
        UseUser("user-1", "stamp-a");
        var validator = CreateValidator(new PermissionStampOptions { IsEnabled = true, RequireStamp = true });
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, SharedUserName),
                new Claim(JwtRegisteredClaimNames.Sub, "user-1")
            ],
            "test"));

        // Act
        var accepted = await validator.IsCurrentAsync(principal, TenantA);

        // Assert
        Assert.False(accepted);
        await _userProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnUnknownUserIsRejected()
    {
        // Arrange
        var validator = CreateValidator();

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a"), TenantA);

        // Assert
        Assert.False(accepted);
    }

    [Fact]
    public async Task ATokenWithoutASubjectIsLookedUpByName()
    {
        // Arrange
        UseNamedUser(TenantA, "stamp-a", "tenant-a-user");
        var validator = CreateValidator();

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a", userId: null), TenantA);

        // Assert
        Assert.True(accepted);
    }

    [Fact]
    public async Task OneTenantsCachedStampDoesNotSatisfyAnotherTenantsRevokedToken()
    {
        // Arrange
        // Same name in two tenants, looked up by name (no sub). A cache keyed without the tenant
        // would let tenant A's lookup satisfy a stale token belonging to tenant B.
        UseNamedUser(TenantA, "stamp-a", "tenant-a-user");
        UseNamedUser(TenantB, "stamp-b-current", "tenant-b-user");
        var validator = CreateValidator();
        var namedPrincipal = (string stamp) => Principal(stamp, userId: null);

        // Act
        var tenantAAccepted = await validator.IsCurrentAsync(namedPrincipal("stamp-a"), TenantA);
        var tenantBAccepted = await validator.IsCurrentAsync(namedPrincipal("stamp-b-revoked"), TenantB);

        // Assert
        Assert.True(tenantAAccepted);
        Assert.False(tenantBAccepted);
    }

    [Fact]
    public async Task ValidationIsSkippedWhenDisabled()
    {
        // Arrange
        var validator = CreateValidator(new PermissionStampOptions { IsEnabled = false });

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("anything"), TenantA);

        // Assert
        Assert.True(accepted);
        await _userProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AUserStoreExceptionIsNotSwallowed()
    {
        // Arrange
        _userProvider
            .FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>())
            .Returns<Task<User?>>(_ => throw new InvalidOperationException("store unavailable"));
        var validator = CreateValidator();

        // Act
        var act = () => validator.IsCurrentAsync(Principal("stamp-a"), TenantA).AsTask();

        // Assert
        await Assert.ThrowsAsync<InvalidOperationException>(act);
    }
}
