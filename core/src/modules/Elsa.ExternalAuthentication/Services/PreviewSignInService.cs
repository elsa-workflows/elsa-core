using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.ExternalAuthentication.Contracts;
using Elsa.ExternalAuthentication.Models;
using Elsa.ExternalAuthentication.Notifications;
using Elsa.ExternalAuthentication.Options;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Elsa.ExternalAuthentication.Services;

/// <summary>Executes an administrator-bound adapter flow without resolving links, provisioning users, sessions, or credentials.</summary>
public sealed class PreviewSignInService(
    IdentityProviderConnectionManagementService management,
    IExternalAuthenticationAdapterRegistry adapters,
    IEnumerable<ISecretBindingResolver> secretBindingResolvers,
    IEnumerable<IUnlinkedIdentityPolicy> policies,
    IExternalIdentityProvisioner provisioner,
    IPermissionGrantResolver permissionGrants,
    IExternalAuthenticationStateStore stateStore,
    IPreviewResultStore results,
    IExternalAuthenticationHandleHasher handles,
    IDataProtectionProvider dataProtection,
    ExternalAuthenticationCallbackTenant callbackTenant,
    ISystemClock clock,
    IOptions<ExternalAuthenticationOptions> options,
    ExternalAuthenticationSecurityNotifier notifier)
{
    private const string StartPurpose = "PreviewStart";
    private readonly IReadOnlyDictionary<string, ISecretBindingResolver> _resolvers = secretBindingResolvers.ToDictionary(x => x.Type, StringComparer.Ordinal);
    private readonly IReadOnlyDictionary<string, IUnlinkedIdentityPolicy> _policies = policies.ToDictionary(x => x.Type, StringComparer.Ordinal);

    public async ValueTask<PreviewInitiationResult> InitiateAsync(string connectionId, long expectedRevision, string tenantId, ClaimsPrincipal administrator, CancellationToken cancellationToken = default)
    {
        if (!management.CanManageHostConnections(administrator))
        {
            return new PreviewInitiationResult.Forbidden();
        }
        var lookup = await management.FindAsync(connectionId, tenantId, cancellationToken);
        if (lookup is not ManagementConnectionLookupResult.Found(var connection)) return new PreviewInitiationResult.NotFound();
        if (connection.Connection.Revision != expectedRevision) return new PreviewInitiationResult.PreconditionFailed(connection.Connection.Revision);
        var adminId = ActorId(administrator);
        if (adminId is null) return new PreviewInitiationResult.Forbidden();
        var nonce = Opaque();
        var handle = callbackTenant.ProtectNonce(nonce, options.Value.Lifetimes.PreviewLifetime);
        var transaction = new BrokerTransaction
        {
            HandleHash = handles.Hash(nonce), Purpose = BrokerTransactionPurpose.Preview, ClientId = adminId,
            CallbackUri = new($"/external-authentication/previews/{Uri.EscapeDataString(handle)}/authorize", UriKind.Relative),
            ReturnPath = "/", TenantId = tenantId, ConnectionId = connection.Connection.Id,
            ConnectionMaterialRevision = connection.Connection.MaterialRevision, PkceChallenge = string.Empty,
            ExpiresAt = clock.UtcNow.Add(options.Value.Lifetimes.PreviewLifetime)
        };
        await stateStore.PutAsync(StartPurpose, transaction.HandleHash, transaction, transaction.ExpiresAt, cancellationToken);
        return new PreviewInitiationResult.Started(handle, transaction.ExpiresAt);
    }

    /// <summary>
    /// Continues a preview from the opaque, one-time browser handle created by an authorized administrator.
    /// The browser navigation is anonymous because it cannot carry Studio's bearer credential. The handle stays
    /// free of the tenant id so a long one cannot push the authorize route segment past the IIS/HTTP.sys
    /// 260-character limit (#9342); the tenant rides beside it, and the stored PreviewStart record stays the
    /// authority on both. A handle issued before that change keeps its tenant inside the protected payload:
    /// the embedded tenant decides when the query has none, and a query tenant that disagrees with it is
    /// rejected before any store access.
    /// </summary>
    public async ValueTask<PreviewAuthorizeResult> AuthorizeAsync(string previewHandle, string? tenantId, CancellationToken cancellationToken = default)
    {
        // Validate the handle before the tenant lookup so an invalid or disagreeing handle never reaches the
        // tenant finder.
        var handle = callbackTenant.TryUnprotectHandle(previewHandle);
        if (handle is null)
            return new PreviewAuthorizeResult.Invalid();
        string? effectiveTenantId;
        if (handle.EmbeddedTenantId is null)
            effectiveTenantId = tenantId;
        else if (string.IsNullOrWhiteSpace(tenantId))
            effectiveTenantId = handle.EmbeddedTenantId;
        else if (callbackTenant.MatchesStoredTenantId(handle.EmbeddedTenantId, tenantId))
            effectiveTenantId = tenantId;
        else
            return new PreviewAuthorizeResult.Invalid();
        var resolved = await callbackTenant.TryResolveTenantAsync(effectiveTenantId, cancellationToken);
        if (resolved is null)
            return new PreviewAuthorizeResult.Invalid();
        using var opened = resolved.Push();
        var taken = await stateStore.TryTakeAsync<BrokerTransaction>(StartPurpose, handles.Hash(handle.Nonce), cancellationToken);
        if (taken is not TakeResult<BrokerTransaction>.Taken { Value: var transaction } || !callbackTenant.MatchesStoredTenantId(opened.TenantId, transaction.TenantId) || string.IsNullOrWhiteSpace(transaction.ClientId))
            return new PreviewAuthorizeResult.Invalid();
        var lookup = await management.FindAsync(transaction.ConnectionId!, transaction.TenantId, cancellationToken);
        if (lookup is not ManagementConnectionLookupResult.Found(var connection) || !string.Equals(connection.Connection.MaterialRevision, transaction.ConnectionMaterialRevision, StringComparison.Ordinal) || !adapters.TryGet(connection.Connection.AdapterType, out var adapter))
            return new PreviewAuthorizeResult.Invalid();

        var nonce = Opaque();
        var state = callbackTenant.Protect(transaction.TenantId, nonce, transaction.ExpiresAt - clock.UtcNow);
        transaction.HandleHash = handles.Hash(nonce);
        transaction.ClientState = previewHandle;
        var secrets = await ResolveSecretsAsync(connection.Connection.SecretBindings, cancellationToken);
        try
        {
            transaction.SecretGenerationFingerprint = SecretFingerprint(secrets);
            var request = await adapter.CreateAuthorizationRequestAsync(new(connection, secrets, transaction, state, clock), cancellationToken);
            transaction.ProtectedPayload = dataProtection.CreateProtector("Elsa.ExternalAuthentication.AdapterPayload.v1").Protect(request.ProtectedAdapterState);
            await stateStore.PutAsync(BrokerTransactionPurpose.Preview.ToString(), transaction.HandleHash, transaction, transaction.ExpiresAt, cancellationToken);
            return new PreviewAuthorizeResult.Redirect(request.NavigationUri);
        }
        finally { Dispose(secrets); }
    }

    /// <summary>Kept for source and binary compatibility with callers of the pre-#9342 signature: the tenant comes from a previous-format handle's embedded value, or the default tenant otherwise.</summary>
    [Obsolete("Use AuthorizeAsync(string, string?, CancellationToken) and pass the tenant id explicitly, or null to let the handle and the default tenant decide.")]
    public ValueTask<PreviewAuthorizeResult> AuthorizeAsync(string previewHandle, CancellationToken cancellationToken = default)
        => AuthorizeAsync(previewHandle, tenantId: null, cancellationToken);

    public async ValueTask<PreviewCallbackResult> CompleteAsync(string connectionId, string state, IReadOnlyDictionary<string, IReadOnlyCollection<string>> parameters, CancellationToken cancellationToken = default)
    {
        var resolved = await callbackTenant.TryResolveAsync(state, cancellationToken);
        if (resolved is null)
            return new PreviewCallbackResult.Invalid();
        using var opened = resolved.Push();
        var taken = await stateStore.TryTakeAsync<BrokerTransaction>(BrokerTransactionPurpose.Preview.ToString(), handles.Hash(opened.Nonce), cancellationToken);
        if (taken is not TakeResult<BrokerTransaction>.Taken { Value: var transaction } || !callbackTenant.MatchesStoredTenantId(opened.TenantId, transaction.TenantId) || !string.Equals(transaction.ConnectionId, connectionId, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(transaction.ClientState))
            return new PreviewCallbackResult.Invalid();
        var lookup = await management.FindAsync(connectionId, transaction.TenantId, cancellationToken);
        if (lookup is not ManagementConnectionLookupResult.Found(var connection) || !string.Equals(connection.Connection.MaterialRevision, transaction.ConnectionMaterialRevision, StringComparison.Ordinal) || !adapters.TryGet(connection.Connection.AdapterType, out var adapter))
            return new PreviewCallbackResult.Invalid();
        var secrets = await ResolveSecretsAsync(connection.Connection.SecretBindings, cancellationToken);
        try
        {
            if (!string.Equals(transaction.SecretGenerationFingerprint, SecretFingerprint(secrets), StringComparison.Ordinal)) return new PreviewCallbackResult.Invalid();
            var protectedPayload = transaction.ProtectedPayload;
            transaction.ProtectedPayload = dataProtection.CreateProtector("Elsa.ExternalAuthentication.AdapterPayload.v1").Unprotect(protectedPayload);
            ExternalAuthenticationResult authentication;
            try { authentication = await adapter.AuthenticateCallbackAsync(new(connection, secrets, transaction, state, parameters, clock), cancellationToken); }
            finally { transaction.ProtectedPayload = protectedPayload; }
            var existingLink = await provisioner.FindLinkAsync(transaction.TenantId, ConnectionRevisionCalculator.NormalizeKey(connection.Connection.Key), authentication.Identity, cancellationToken);
            var decision = existingLink is null ? await DescribePolicyAsync(connection, authentication, cancellationToken) : "would_sign_in_existing_link";
            var grants = existingLink is null
                ? new([], [new("user_resolution_required", "Permission grants require an existing Elsa user link.")])
                : await permissionGrants.ResolveAsync(new(transaction.TenantId, existingLink.UserId, connection, authentication.Identity, authentication.ProjectedClaims), cancellationToken);
            var result = new PreviewResult(handles.Hash(transaction.ClientState), transaction.ClientId, transaction.TenantId, connection.Connection.Id, connection.Connection.MaterialRevision,
                authentication.Identity.Issuer, Mask(authentication.Identity.Subject), ExternalAuthenticationRedactor.RedactProjectedClaims(authentication.ProjectedClaims, connection.Connection.ClaimProjection.RedactedClaimTypes), decision, grants.Grants, [.. authentication.Warnings, .. grants.Warnings.Select(x => x.Message)], transaction.ExpiresAt, null);
            await results.SaveAsync(result, cancellationToken);
            await notifier.PublishAsync(new IdentityProviderConnectionPreviewed(ExternalAuthenticationSecurityNotifier.Context(transaction.ClientId, transaction.TenantId, connection.Connection.Id, existingLink?.UserId, SecurityEventOutcome.Succeeded, "Identity provider sign-in preview completed."), connection.Connection.MaterialRevision), cancellationToken);
            return new PreviewCallbackResult.Completed();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return new PreviewCallbackResult.Invalid(); }
        finally { Dispose(secrets); }
    }

    public async ValueTask<TakeResult<PreviewResult>> TakeResultAsync(string previewHandle, string tenantId, ClaimsPrincipal administrator, CancellationToken cancellationToken = default)
    {
        if (!management.CanManageHostConnections(administrator))
        {
            return new TakeResult<PreviewResult>.NotFound();
        }
        var adminId = ActorId(administrator);
        if (adminId is null) return new TakeResult<PreviewResult>.NotFound();
        var result = await results.TryTakeAsync(handles.Hash(previewHandle), adminId, cancellationToken);
        return result is TakeResult<PreviewResult>.Taken { Value: var preview } && !string.Equals(preview.TenantId, tenantId, StringComparison.Ordinal) ? new TakeResult<PreviewResult>.NotFound() : result;
    }

    private async ValueTask<string> DescribePolicyAsync(EffectiveIdentityProviderConnection connection, ExternalAuthenticationResult authentication, CancellationToken cancellationToken)
    {
        var selection = connection.Connection.UnlinkedPolicy ?? new PolicySelection(options.Value.UnlinkedIdentityPolicy.DefaultType, 1, default);
        if (!_policies.TryGetValue(selection.Type, out var policy)) return "unlinked_policy_unavailable";
        var decision = await policy.EvaluateAsync(new(connection.Connection.TenantId, connection, authentication.Identity, authentication.ProjectedClaims, selection.Settings), cancellationToken);
        return decision switch
        {
            UnlinkedIdentityDecision.CreateUser => "would_create_user_and_link",
            UnlinkedIdentityDecision.LinkExistingUser => "would_link_existing_user",
            UnlinkedIdentityDecision.Reject => "would_reject_unlinked_identity",
            _ => "unlinked_policy_unknown"
        };
    }

    private async ValueTask<IReadOnlyDictionary<string, ResolvedSecretBinding>> ResolveSecretsAsync(IDictionary<string, SecretBinding> bindings, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, ResolvedSecretBinding>(StringComparer.Ordinal);
        try { foreach (var (name, binding) in bindings) values[name] = await (_resolvers.TryGetValue(binding.ResolverType, out var resolver) ? resolver : throw new InvalidOperationException()).ResolveAsync(binding, cancellationToken); return values; }
        catch { Dispose(values); throw; }
    }
    private static string? ActorId(ClaimsPrincipal user) => user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.FindFirst("sub")?.Value;
    private static string Opaque() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string Mask(string subject) => subject.Length <= 4 ? "****" : subject[..2] + "***" + subject[^2..];
    private static string SecretFingerprint(IReadOnlyDictionary<string, ResolvedSecretBinding> values) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", values.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}:{x.Value.GenerationFingerprint}")))));
    private static void Dispose(IReadOnlyDictionary<string, ResolvedSecretBinding> values) { foreach (var value in values.Values) value.Value.Dispose(); }
}

public abstract record PreviewInitiationResult { private PreviewInitiationResult() { } public sealed record Started(string Handle, DateTimeOffset ExpiresAt) : PreviewInitiationResult; public sealed record NotFound : PreviewInitiationResult; public sealed record PreconditionFailed(long CurrentRevision) : PreviewInitiationResult; public sealed record Forbidden : PreviewInitiationResult; }
public abstract record PreviewAuthorizeResult { private PreviewAuthorizeResult() { } public sealed record Redirect(Uri NavigationUri) : PreviewAuthorizeResult; public sealed record Invalid : PreviewAuthorizeResult; }
public abstract record PreviewCallbackResult { private PreviewCallbackResult() { } public sealed record Completed : PreviewCallbackResult; public sealed record Invalid : PreviewCallbackResult; }
