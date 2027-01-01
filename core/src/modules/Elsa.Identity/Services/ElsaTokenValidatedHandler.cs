using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Constants;
using Elsa.Identity.Options;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using JsonWebToken = Microsoft.IdentityModel.JsonWebTokens.JsonWebToken;

namespace Elsa.Identity.Services;

/// <summary>
/// Runs Elsa Identity's token-validated checks after the host's own handler, in a fixed order:
/// token use, BoundTenant backfill, permission stamp (access tokens) and session revocation (refresh tokens).
/// </summary>
internal sealed class ElsaTokenValidatedHandler(
    IdentityTokenOptions identityTokenOptions,
    SessionRevoker? sessionRevoker = null,
    PermissionStampValidator? permissionStampValidator = null,
    IOptions<PermissionStampOptions>? permissionStampOptions = null)
{
    /// <summary>
    /// Applies the checks for <paramref name="requiredTokenUse"/> to a token that has already passed the host handler
    /// and the failed/none short-circuit.
    /// </summary>
    public async Task ValidateAsync(TokenValidatedContext context, string requiredTokenUse)
    {
        var tokenUse = context.Principal?.FindFirst(TokenUse.ClaimType)?.Value;

        if (!string.Equals(tokenUse, requiredTokenUse, StringComparison.Ordinal))
        {
            context.Fail($"The token is not a valid {requiredTokenUse} token.");
            return;
        }

        if (context.Principal?.Identity is ClaimsIdentity identity && !identity.HasClaim(claim => claim.Type == TenantPrincipalClaims.BoundTenant))
        {
            // Existing signed Elsa tokens carry the previously configured tenant claim, or imply the default tenant.
            var tenantIds = identity.FindAll(identityTokenOptions.TenantIdClaimsType).Select(claim => claim.Value).Distinct(StringComparer.Ordinal).ToArray();
            if (tenantIds.Length > 1)
            {
                context.Fail("The token has inconsistent tenant claims.");
                return;
            }

            identity.AddClaim(new(TenantPrincipalClaims.BoundTenant, tenantIds.SingleOrDefault().NormalizeTenantId()));
        }

        if (string.Equals(requiredTokenUse, TokenUse.Access, StringComparison.Ordinal))
        {
            await RejectStalePermissionStampAsync(context);
        }

        if (string.Equals(requiredTokenUse, TokenUse.Refresh, StringComparison.Ordinal))
        {
            await RejectRevokedSessionAsync(context);
        }
    }

    private async Task RejectStalePermissionStampAsync(TokenValidatedContext context)
    {
        var stampOptions = permissionStampOptions?.Value;
        if (stampOptions is not { IsEnabled: true })
        {
            return;
        }

        var validator = permissionStampValidator
                        ?? throw new InvalidOperationException($"No service for type '{typeof(PermissionStampValidator)}' has been registered.");

        if (!await validator.IsCurrentAsync(context.Principal!, context.HttpContext.RequestAborted))
        {
            context.Fail("The token's permissions are no longer current.");
        }
    }

    private async Task RejectRevokedSessionAsync(TokenValidatedContext context)
    {
        var identity = (ClaimsIdentity)context.Principal!.Identity!;
        var refreshToken = context.SecurityToken switch
        {
            JsonWebToken token => token.EncodedToken,
            JwtSecurityToken token => token.RawData,
            var token => throw new InvalidOperationException($"Cannot read a refresh token of type {token.GetType().Name}.")
        };
        var session = SignInSessionReader.GetSession(identity, refreshToken);
        var revoker = sessionRevoker
                      ?? throw new InvalidOperationException($"No service for type '{typeof(SessionRevoker)}' has been registered.");

        if (await revoker.IsRevokedAsync(session.Id, context.HttpContext.RequestAborted))
        {
            context.Fail("The refresh token has been revoked.");
            return;
        }

        // Refreshing continues the session, including the one derived for a token issued before sessions existed.
        if (!identity.HasClaim(x => x.Type == CustomClaimTypes.SessionId))
        {
            identity.AddClaim(new(CustomClaimTypes.SessionId, session.Id));
        }
    }
}
