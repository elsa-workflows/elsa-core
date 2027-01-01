using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Elsa.Identity.Constants;
using Elsa.Identity.Models;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Elsa.Identity.Services;

/// <summary>
/// Reads the sign-in session named by a refresh-token identity.
/// </summary>
public static class SignInSessionReader
{
    /// <summary>
    /// The session <paramref name="refreshToken"/> belongs to. A refresh token issued before sessions existed carries
    /// none, so it gets one derived from the token itself, which refreshing then carries over, and that expires with it.
    /// </summary>
    /// <param name="refreshTokenIdentity">The identity validated from <paramref name="refreshToken"/>.</param>
    /// <param name="refreshToken">The serialized refresh token.</param>
    public static SignInSession GetSession(ClaimsIdentity refreshTokenIdentity, string refreshToken)
    {
        return FindSession(refreshTokenIdentity)
               ?? new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken))), GetSessionExpiresAt(refreshTokenIdentity));
    }

    /// <summary>
    /// The session named by the specified identity. The refresh-token scheme puts it on the identity it authenticates,
    /// including the session derived for a refresh token issued before sessions existed. <c>null</c> when there is
    /// none, as with a custom refresh-token scheme, whose tokens are not Elsa Identity's to revoke.
    /// </summary>
    public static SignInSession? FindSession(ClaimsIdentity refreshTokenIdentity)
    {
        var sessionId = refreshTokenIdentity.FindFirst(CustomClaimTypes.SessionId)?.Value;

        return string.IsNullOrWhiteSpace(sessionId) ? null : new(sessionId, GetSessionExpiresAt(refreshTokenIdentity));
    }

    /// <summary>
    /// The later of the session-expiry claim and the token <c>exp</c> claim. A claim that is missing or does not parse
    /// as Unix seconds is treated as <see cref="DateTimeOffset.MinValue"/>. A refresh token issued before sessions
    /// carried their expiry therefore knows no expiry of its session later than its own.
    /// </summary>
    public static DateTimeOffset GetSessionExpiresAt(ClaimsIdentity refreshTokenIdentity)
    {
        var sessionExpiresAtValue = refreshTokenIdentity.FindFirst(CustomClaimTypes.SessionExpiresAt)?.Value;
        DateTimeOffset sessionExpiresAt;
        if (long.TryParse(sessionExpiresAtValue, NumberStyles.None, CultureInfo.InvariantCulture, out var sessionExpiresAtSeconds))
        {
            sessionExpiresAt = DateTimeOffset.FromUnixTimeSeconds(sessionExpiresAtSeconds);
        }
        else
        {
            sessionExpiresAt = DateTimeOffset.MinValue;
        }

        var tokenExpiresAtValue = refreshTokenIdentity.FindFirst(JwtRegisteredClaimNames.Exp)?.Value;
        DateTimeOffset tokenExpiresAt;
        if (long.TryParse(tokenExpiresAtValue, NumberStyles.None, CultureInfo.InvariantCulture, out var tokenExpiresAtSeconds))
        {
            tokenExpiresAt = DateTimeOffset.FromUnixTimeSeconds(tokenExpiresAtSeconds);
        }
        else
        {
            tokenExpiresAt = DateTimeOffset.MinValue;
        }

        if (sessionExpiresAt > tokenExpiresAt)
        {
            return sessionExpiresAt;
        }

        return tokenExpiresAt;
    }
}
