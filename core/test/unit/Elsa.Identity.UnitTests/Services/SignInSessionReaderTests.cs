using System.Security.Claims;
using Elsa.Identity.Constants;
using Elsa.Identity.Models;
using Elsa.Identity.Services;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Elsa.Identity.UnitTests.Services;

public class SignInSessionReaderTests
{
    [Fact]
    public void SessionIsReadFromTheRefreshToken()
    {
        // Arrange
        var identity = Identity((CustomClaimTypes.SessionId, "session-a"), (CustomClaimTypes.SessionExpiresAt, "2000000000"), (JwtRegisteredClaimNames.Exp, "1900000000"));
        var expected = new SignInSession("session-a", DateTimeOffset.FromUnixTimeSeconds(2000000000));

        // Assert
        Assert.Equal(expected, SignInSessionReader.GetSession(identity, "token-a"));
        Assert.Equal(expected, SignInSessionReader.FindSession(identity));
    }

    [Fact]
    public void RefreshTokenWithoutSessionGetsOneDerivedFromTheTokenThatExpiresWithIt()
    {
        // Arrange
        var identity = Identity((JwtRegisteredClaimNames.Exp, "2000000000"));

        // Act
        var session = SignInSessionReader.GetSession(identity, "token-a");

        // Assert
        Assert.Equal(session, SignInSessionReader.GetSession(identity, "token-a"));
        Assert.NotEqual(session.Id, SignInSessionReader.GetSession(identity, "token-b").Id);
        Assert.DoesNotContain("token-a", session.Id, StringComparison.Ordinal);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(2000000000), session.ExpiresAt);
    }

    [Fact]
    public void AnIdentityWithoutSessionNamesNone()
    {
        // Arrange
        var identity = Identity((JwtRegisteredClaimNames.Exp, "2000000000"));

        // Assert
        Assert.Null(SignInSessionReader.FindSession(identity));
    }

    [Fact]
    public void SessionExpiryWhenOnlyExpIsPresentIsTheExpInstant()
    {
        // Arrange
        var identity = Identity((JwtRegisteredClaimNames.Exp, "2000000000"));

        // Assert
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(2000000000), SignInSessionReader.GetSessionExpiresAt(identity));
    }

    [Fact]
    public void SessionExpiryWhenOnlyTheSessionExpiryClaimIsPresentIsThatInstant()
    {
        // Arrange
        var identity = Identity((CustomClaimTypes.SessionExpiresAt, "1900000000"));

        // Assert
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1900000000), SignInSessionReader.GetSessionExpiresAt(identity));
    }

    [Fact]
    public void SessionExpiryWhenBothClaimsArePresentIsTheLaterInstant()
    {
        // Arrange
        var sessionLater = Identity((CustomClaimTypes.SessionExpiresAt, "2000000000"), (JwtRegisteredClaimNames.Exp, "1900000000"));
        var expLater = Identity((CustomClaimTypes.SessionExpiresAt, "1900000000"), (JwtRegisteredClaimNames.Exp, "2000000000"));

        // Assert
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(2000000000), SignInSessionReader.GetSessionExpiresAt(sessionLater));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(2000000000), SignInSessionReader.GetSessionExpiresAt(expLater));
    }

    [Fact]
    public void SessionExpiryWhenNeitherClaimParsesIsDateTimeOffsetMinValue()
    {
        // Arrange
        var identity = Identity((CustomClaimTypes.SessionExpiresAt, "not-a-unix-time"), (JwtRegisteredClaimNames.Exp, "also-not"));

        // Assert
        Assert.Equal(DateTimeOffset.MinValue, SignInSessionReader.GetSessionExpiresAt(identity));
    }

    private static ClaimsIdentity Identity(params (string Type, string Value)[] claims) => new(claims.Select(x => new Claim(x.Type, x.Value)));
}
