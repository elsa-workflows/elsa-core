using System.Globalization;
using System.Security.Claims;
using Elsa;
using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Constants;
using Elsa.Identity.Contracts;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Elsa.Identity.Services;

/// <summary>
/// Creates signed Elsa JWTs from trusted issuance data.
/// </summary>
public sealed class DefaultElsaTokenService(ISystemClock systemClock, IOptions<IdentityTokenOptions> identityTokenOptions) : IElsaTokenService
{
    /// <inheritdoc />
    public ValueTask<IssuedAccessToken> IssueAccessTokenAsync(TokenIssuanceContext context, CancellationToken cancellationToken = default)
    {
        return IssueTokenAsync(context, TokenUse.Access, systemClock.UtcNow.Add(identityTokenOptions.Value.AccessTokenLifetime), [], cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The refresh token carries the session it belongs to: <see cref="TokenIssuanceContext.Session"/> when the
    /// context continues one, otherwise a new session. It also carries the session's latest refresh-token expiry, so a
    /// revocation made with it outlives the tokens it was refreshed from, whatever lifetime they were issued with.
    /// </remarks>
    public ValueTask<IssuedAccessToken> IssueRefreshTokenAsync(TokenIssuanceContext context, CancellationToken cancellationToken = default)
    {
        var session = context.Session;
        var expiresAt = systemClock.UtcNow.Add(identityTokenOptions.Value.RefreshTokenLifetime);
        var sessionExpiresAt = session?.ExpiresAt > expiresAt ? session.ExpiresAt : expiresAt;
        Claim[] sessionClaims =
        [
            new(CustomClaimTypes.SessionId, session?.Id ?? Guid.NewGuid().ToString("N")),
            new(CustomClaimTypes.SessionExpiresAt, EpochTime.GetIntDate(sessionExpiresAt.UtcDateTime).ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
        ];
        return IssueTokenAsync(context, TokenUse.Refresh, expiresAt, sessionClaims, cancellationToken);
    }

    private ValueTask<IssuedAccessToken> IssueTokenAsync(
        TokenIssuanceContext context,
        string tokenUse,
        DateTimeOffset expiresAt,
        IEnumerable<Claim> tokenUseClaims,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tokenOptions = identityTokenOptions.Value;

        if (string.IsNullOrWhiteSpace(tokenOptions.SigningKey))
            throw new InvalidOperationException("No signing key configured");
        if (string.IsNullOrWhiteSpace(tokenOptions.Issuer))
            throw new InvalidOperationException("No issuer configured");
        if (string.IsNullOrWhiteSpace(tokenOptions.Audience))
            throw new InvalidOperationException("No audience configured");

        // sub is the stable user id. Refresh-token exchange resolves the user by this claim so a
        // later account that reuses the same name cannot inherit still-valid tokens.
        var includeGrantClaims = string.Equals(tokenUse, TokenUse.Access, StringComparison.Ordinal);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, context.User.Id),
            new(JwtRegisteredClaimNames.Name, context.User.Name)
        };
        claims.AddRange(context.AdditionalClaims.Where(claim => KeepAdditionalClaim(claim, includeGrantClaims)));
        claims.Add(new(TenantPrincipalClaims.BoundTenant, context.User.TenantId.NormalizeTenantId()));

        if (!string.IsNullOrWhiteSpace(context.User.TenantId) &&
            tokenOptions.TenantIdClaimsType is not (TenantPrincipalClaims.BoundTenant or TenantPrincipalClaims.HostAdministrator))
            claims.Add(new Claim(tokenOptions.TenantIdClaimsType, context.User.TenantId));

        if (!string.IsNullOrWhiteSpace(context.ExternalAuthenticationSessionId))
            claims.Add(new Claim(CustomClaimTypes.ExternalAuthenticationSessionId, context.ExternalAuthenticationSessionId));

        if (includeGrantClaims)
        {
            claims.AddRange(context.Roles.Select(x => new Claim(ClaimTypes.Role, x)));
            claims.AddRange(PermissionClaims(context.Permissions));
        }

        claims.Add(new Claim(TokenUse.ClaimType, tokenUse));
        claims.AddRange(tokenUseClaims);

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = expiresAt.UtcDateTime,
            Issuer = tokenOptions.Issuer,
            Audience = tokenOptions.Audience,
            SigningCredentials = new SigningCredentials(tokenOptions.CreateSecurityKey(), SecurityAlgorithms.HmacSha256Signature)
        };
        var token = new JsonWebTokenHandler().CreateToken(descriptor);

        return ValueTask.FromResult(new IssuedAccessToken(token, expiresAt));
    }

    /// <summary>
    /// Elsa access tokens always carry <see cref="PermissionNames.ClaimType"/>. Zero grants become
    /// <see cref="PermissionNames.None"/> so a missing claim can keep meaning "unknown". Refresh tokens
    /// omit grant claims; refresh re-reads roles from the store.
    /// </summary>
    private static IEnumerable<Claim> PermissionClaims(IReadOnlyCollection<string> permissions)
    {
        if (permissions.Count == 0)
        {
            return [new Claim(PermissionNames.ClaimType, PermissionNames.None)];
        }

        return permissions.Select(permission => new Claim(PermissionNames.ClaimType, permission));
    }

    // Refresh tokens keep additional claims that are not grants. Role, permissions, and the
    // permission stamp follow the same access-only rule whether they arrived via the dedicated
    // collections or AdditionalClaims.
    private static bool KeepAdditionalClaim(Claim claim, bool includeGrantClaims)
    {
        if (claim.Type is TenantPrincipalClaims.BoundTenant or TenantPrincipalClaims.HostAdministrator)
        {
            return false;
        }

        return includeGrantClaims ||
               claim.Type is not (ClaimTypes.Role or "role" or PermissionNames.ClaimType or PermissionStampCalculator.ClaimType);
    }
}
