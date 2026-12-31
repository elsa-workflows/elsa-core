# Identity, Tenancy, And Security

Elsa security and tenancy are split across identity, SAS token, tenant, tenant HTTP routing, API authorization, and persistence packages.

## Identity

Start in [src/modules/Elsa.Identity](../../src/modules/Elsa.Identity).

[IdentityFeature](../../src/modules/Elsa.Identity/Features/IdentityFeature.cs) registers:

- identity token options
- API key options
- users, applications, and roles options
- memory stores for users, applications, and roles
- user, application, and role providers
- user and role managers
- secret hashing
- access token issuing
- API key generation/parsing
- tenant resolvers based on claims and current user
- FastEndpoints assembly

Identity supports store-based providers, configuration-based providers, and admin bootstrap providers.

## Authentication

[DefaultAuthenticationFeature](../../src/modules/Elsa.Identity/Features/DefaultAuthenticationFeature.cs) wires default authentication. The reference server calls:

```csharp
elsa
    .UseIdentity(...)
    .UseDefaultAuthentication();
```

See [src/apps/Elsa.Server.Web/Program.cs](../../src/apps/Elsa.Server.Web/Program.cs).

Identity JWTs include a `token_use` claim. API bearer authentication accepts only access tokens (`token_use=access`), while `/identity/refresh-token` uses a dedicated refresh-token bearer scheme and accepts only refresh tokens (`token_use=refresh`). Clients should not send refresh tokens to normal API endpoints or access tokens to the refresh endpoint.

Refresh resolves the caller only when every `sub` and inbound-mapped `NameIdentifier` value agrees on one non-blank id. A missing, blank, conflicting, or unknown subject is `401`, the same as an invalid token — not `200` with `isAuthenticated: false`. 3.0–3.7 also issued refresh tokens without `sub`, but the refresh scheme already rejects those because they lack `token_use`. 3.8.0-preview1 is the only release whose refresh-scheme-accepted tokens lacked `sub`, and they had a 2-hour lifetime. See [refresh-token user resolution](../migrations/refresh-token-user-resolution.md).

Elsa-issued access and refresh tokens always carry a `permissions` claim. Each grant is one value (`permissions` is a JSON array when there are two or more). A caller whose roles grant nothing receives the sentinel `none`, which is not a grant: it exists so clients can tell a known empty set from a token that omits the claim entirely. Third-party OIDC tokens that do not carry Elsa permissions keep omitting the claim, which remains unknown rather than a known empty set.

JWT signing keys must be configured with a secure random value before production startup. Missing keys, weak keys shorter than 32 ASCII characters, and known public defaults are rejected by options startup validation. Known public defaults are only tolerated in the explicit `Development` or `Demo` environments for local/demo hosts. Use environment variables or a secrets manager, such as `Identity__Tokens__SigningKey` for code-first hosts or `CShells__Shells__Default__Features__Identity__SigningKey` for shell-based hosts.

### Signing Out

Each sign-in starts a session. Its refresh token carries the session ID in the `elsa:session_id` claim, and every refresh token obtained by refreshing it carries the same ID. Each one also carries, in `elsa:session_exp`, the latest expiry of the refresh tokens it was refreshed through, including its own. `POST /identity/logout` ends a session of Elsa Identity (JWT) refresh tokens:

```http
POST /identity/logout
Authorization: Bearer <access token>
Content-Type: application/json

{ "refreshToken": "<refresh token>" }
```

| Response | When |
| --- | --- |
| `204 No Content` | The session is revoked. Also returned when it already was, when the refresh token has expired (its session is still revoked), and when the token is not one Elsa Identity recognises, so a client can always sign out. |
| `400 Bad Request` | `refreshToken` is missing, or is a token of this deployment that is not a refresh token, such as the access token. |
| `403 Forbidden` | The refresh token does not belong to the caller: it was issued to another user, to the same user in a different tenant than the access token, or it has no subject. |
| `401 Unauthorized` | No valid access token. |

The endpoint requires a valid access token. A client whose access token has expired refreshes first, then calls logout with the new refresh token, which belongs to the same session.

Opaque refresh tokens issued by the External Authentication broker (`<sessionId>.<secret>`) are not Elsa Identity tokens: this endpoint answers `204` for them without revoking anything. They are revoked through the broker's own sign-out and session revocation.

After that, `/identity/refresh-token` answers `401` for every refresh token of the session, including those it held before its latest refresh, exactly as it does for an invalid or expired token. The external authentication broker's `refresh_token` grant refuses them as well. Other sessions of the same user are unaffected; there is no "sign out everywhere".

**Access tokens are not revoked.** One already issued stays valid until it expires, which `AccessTokenLifetime` (default 15 minutes) bounds, so clients discard it themselves when signing out. A denylist would put a store lookup on every authenticated request on every node to shorten a window that short; refresh is the only call that consults revocations.

Revocations are kept by `IRevokedSessionStore` until the later of the presented refresh token's `elsa:session_exp` and one `RefreshTokenLifetime` after sign-out, plus a margin for clock skew, and pruned when the next session is revoked. Signing out of the same session again can extend a revocation, never shorten it. The default store is in memory: revocations are lost on restart and not shared between nodes, so a revoked refresh token keeps working on any other node until it expires. Deployments with more than one node, or that must survive a restart, use a durable Identity persistence provider: EF Core (`identity.UseEntityFrameworkCore(...)`, or a provider's Identity persistence shell feature) stores them in the `RevokedSessions` table added by the `RevokedSessions` migration; MongoDB (`identity.UseMongoDb(...)`) stores them in the `revoked_sessions` collection indexed on `ExpiresAt`; Dapper (`identity.UseDapper(...)`) stores them in the `RevokedSessions` table added by the Identity V3.13 migration. A custom persistence provider registers its own `IRevokedSessionStore`, whose `AddOrExtendAsync` must keep the later expiry of two revocations of the same session, also when they are written concurrently.

A revocation therefore outlives every refresh token of the session issued with a lifetime no longer than the current `RefreshTokenLifetime`, and every refresh token the presented one was refreshed from, whatever lifetime they were issued with, so raising `RefreshTokenLifetime` is safe. Lowering it leaves one gap, for at most the old lifetime: a refresh token issued with the old, longer lifetime that the presented one was not refreshed from can outlive the revocation, and works again once the revocation is pruned. That takes a session refreshed twice from the same token, such as a copy of it, or signing out with an older refresh token than the session's newest; a client that signs out with its newest refresh token, and whose tokens were not copied, is covered.

Apply the `RevokedSessions` migration before upgraded hosts refresh tokens, otherwise refresh fails; automatic startup migration covers it unless disabled (`RunMigrations = false`). See the [authorization model migration guide](../migrations/authorization-model.md#signing-out-revokes-the-session).

Refresh tokens issued before sessions existed keep working. Each one derives its own session ID from its hash, and a token refreshed from it carries that ID. A chain that was already refreshed before the upgrade has no session claim on its older tokens, so signing out with the newest token revokes only the session derived from that token. Older pre-upgrade tokens of the same chain stay valid for the remaining time under their issued expiry, which can outlast the current `RefreshTokenLifetime` if that setting was lowered during the upgrade.

A custom `IAccessTokenIssuer` must implement `IssueTokensAsync(User, SignInSession? session, ...)`, which has no default implementation, and continue `session` in the refresh token it issues, for example by passing it to `IElsaTokenService.IssueRefreshTokenAsync` as `TokenIssuanceContext.Session`. See the [migration guide](../migrations/authorization-model.md#breaking-change-custom-iaccesstokenissuer-implementations).

## Default Admin Bootstrap

The default admin bootstrap is documented in [src/modules/Elsa.Identity/README.md](../../src/modules/Elsa.Identity/README.md) and [ADR 0010](../../../docs/adr/0010-default-admin-user-bootstrap-for-initial-identity-access.md).

Key points:

- It creates initial admin role/user idempotently.
- It is recommended for initial identity access.
- Do not keep development defaults in production.
- Shell-based configuration uses `DefaultAdminUser` shell feature.
- Code-first configuration uses `identity.UseDefaultAdmin(...)`.

## SAS Tokens

[SasTokensFeature](../../src/modules/Elsa.SasTokens/Features/SasTokensFeature.cs) registers data protection and `ITokenService`. Workflow API depends on SAS tokens. The default data protection application name is `Elsa Workflows`.

Use SAS tokens for protected links or temporary access flows where the API expects signed token semantics.

## Tenancy

Start in [src/modules/Elsa.Tenants](../../src/modules/Elsa.Tenants).

Key features:

- [TenantsFeature](../../src/modules/Elsa.Tenants/Features/TenantsFeature.cs): enables tenant resolution pipeline, tenant options, and tenant resolver services.
- [TenantManagementFeature](../../src/modules/Elsa.Tenants/Features/TenantManagementFeature.cs): registers tenant store, defaulting to memory.
- [TenantManagementEndpointsFeature](../../src/modules/Elsa.Tenants/Features/TenantManagementEndpointsFeature.cs): exposes tenant management endpoints.

Tenant providers:

- configuration-based tenants provider
- store-based tenants provider

The reference server enables configuration-based tenants, `UseTenantHttpRouting`, and a tenant resolver pipeline of `RoutePrefixTenantResolver` (HTTP prefix such as `/tenant-1/workflows/...`) and `CurrentUserTenantResolver` (authenticated user).

## ASP.NET Core Tenant Routing

[Elsa.Tenants.AspNetCore](../../src/modules/Elsa.Tenants.AspNetCore) integrates tenants with HTTP routing.

[MultitenantHttpRoutingFeature](../../src/modules/Elsa.Tenants.AspNetCore/Features/MultitenantHttpRoutingFeature.cs):

- is a dependency of `HttpFeature` and `TenantsFeature`
- configures HTTP endpoint routes and base path providers to use tenant prefixes
- registers route-prefix, header, and host tenant resolvers
- lets hosts configure tenant header and HTTP tenancy options

This feature is important when HTTP workflow routes must be tenant-aware.

## Tenant Persistence Conventions

Persistence is tenant-aware through EF Core model/saving handlers and tenant-aware DbContext factory decoration. ADRs explain conventions:

- [ADR 0008: Empty String As Default Tenant ID](../../../docs/adr/0008-empty-string-as-default-tenant-id.md)
- [ADR 0009: Asterisk Sentinel Value For Tenant-Agnostic Entities](../../../docs/adr/0009-asterisk-sentinel-value-for-tenant-agnostic-entities.md)

When changing persisted entities, verify tenant ID behavior and default tenant semantics.

## API Authorization

A permission is `{resource}:{verb}` — a hierarchical resource path paired with a verb. Both axes are open and contributed by modules; see [ADR 0025](../../../docs/adr/0025-two-axis-authorization-model.md) for why neither is a closed set.

A trailing `*` on the resource axis matches the named node and every descendant, so `workflows/*:view` is one grant covering every resource beneath `workflows/`, including ones added in later releases. `*` as a verb matches any verb, and `*:*` is superuser. Wildcards are the only construct with forward reach; there are no aggregates and no verb implies another.

**The catalog is the authoritative list.** `GET /identity/permissions` returns every registered resource with the verbs it accepts, so no client should hard-code permission strings. `GET /identity/permissions/reach` reports what a wildcard grant currently covers, and `GET /identity/me/permissions` returns the caller's own effective grants.

Endpoints declare their requirement with `RequirePermission(resource, verb)`, referencing the constant its owning module declares in `Permissions/<Module>Permissions.cs` alongside the descriptor, so the two cannot drift. An endpoint that accepts any one of several permissions declares `RequireAnyPermission((resource, verb), ...)`. An endpoint that needs an identity but no grant declares `RequireAuthenticatedOnly()`; one that needs neither declares `AllowAnonymous()`. An automated gate fails the build if an endpoint declares none of these. `EndpointPermissionRegistry.FindRequirement` reports the permissions each endpoint declared.

Deployment read-only mode is a separate axis and keeps its own enforcement — see [AuthorizationPolicies](../../src/modules/Elsa.Workflows.Api/Constants/AuthorizationPolicies.cs) and [NotReadOnlyRequirement](../../src/modules/Elsa.Workflows.Api/Requirements/NotReadOnlyRequirement.cs). A caller holding every grant is still refused while the deployment is read-only, which is why it is not expressible as a permission.

Upgrading from the previous `verb:resource` vocabulary is a breaking change; see [the migration guide](../migrations/authorization-model.md).

## Secrets

Start in [src/modules/Elsa.Secrets](../../src/modules/Elsa.Secrets).

[SecretsFeature](../../src/modules/Elsa.Secrets/Features/SecretsFeature.cs) registers secrets services and FastEndpoints. It provides:

- [ISecretManager](../../src/modules/Elsa.Secrets/Contracts/ISecretManager.cs): create, get, rotate, revoke, delete, and test secrets.
- [ISecretResolver](../../src/modules/Elsa.Secrets/Contracts/ISecretResolver.cs): resolve the latest active secret value by immutable technical name.
- [ISecretStore](../../src/modules/Elsa.Secrets/Contracts/ISecretStore.cs) / [ISecretStoreRegistry](../../src/modules/Elsa.Secrets/Contracts/ISecretStoreRegistry.cs): pluggable backend stores.
- [ISecretTypeRegistry](../../src/modules/Elsa.Secrets/Contracts/ISecretTypeRegistry.cs): extensible secret types (text, RSA key, X.509 certificate reference).
- [ISecretRepository](../../src/modules/Elsa.Secrets/Contracts/ISecretRepository.cs): durable secret and version storage.

### Built-In Stores

| Store | Class | Notes |
| --- | --- | --- |
| Elsa-managed encrypted store | [EncryptedSecretStore](../../src/modules/Elsa.Secrets/Stores/EncryptedSecretStore.cs) | Encrypts values with data protection. Default writable store. |
| Configuration-backed read-only | [ConfigurationSecretStore](../../src/modules/Elsa.Secrets/Stores/ConfigurationSecretStore.cs) | Maps configuration keys to secret values. Read-only; cannot be written from the API. |

### Secret Versioning

Each logical secret has an immutable technical name. `ISecretManager.RotateAsync` creates a new active version and retires the previous active version. Runtime code always resolves the latest active version; expired or revoked secrets fail resolution with a non-secret error.

### Management Endpoints

Routes under `/elsa/api` (Elsa route prefix applies):

| Route | Permission |
| --- | --- |
| `GET /secrets` | `read:secrets` |
| `GET /secrets/{name}` | `read:secrets` |
| `POST /secrets` | `write:secrets` |
| `DELETE /secrets/{name}` | `delete:secrets` |
| `POST /secrets/{name}/rotate` | `write:secrets` |
| `POST /secrets/{name}/revoke` | `write:secrets` |
| `POST /secrets/{name}/test` | `test:secrets` |
| `POST /secrets/picker` | `read:secrets` |
| `GET /secrets/descriptors` | `read:secrets` |

Permission constants are in [SecretsResourcePermissions](../../src/modules/Elsa.Secrets/Permissions/SecretsResourcePermissions.cs).

### Using Secrets In Workflows

Activities with sensitive inputs can use the `Secret` expression in place of a literal value. Studio presents this as a no-code picker for inputs marked as sensitive, such as the HTTP Request `Authorization` input. The picker stores a `SecretReference` with the secret name, optional type, and optional scope; it does not store the current secret value in the workflow definition.

At runtime, the `Secret` expression calls `ISecretResolver` at the point of use and returns the latest active version. Rotating a secret through `ISecretManager.RotateAsync` updates future workflow runs without editing workflow JSON. If a reference includes a type or scope, resolution must match those constraints; for example, a text token reference should not resolve an RSA key, and a `production` reference should not resolve a `development` secret. Expired, revoked, missing, or incompatible secrets fail with a non-secret error message.

Sensitive activity inputs are not written to activity state after evaluation. Prefer a `Secret` expression for credentials such as bearer tokens, API keys, passwords, and connection strings instead of literals, variables, logs, workflow outputs, incident messages, or custom headers that are not marked sensitive. Treat any custom activity input that can carry credentials as sensitive by setting `CanContainSecrets = true`.

JavaScript expressions can resolve secrets when the host enables `Elsa.Secrets.JavaScript`:

```javascript
const token = await getSecret("crm:token");
return `Bearer ${token}`;
```

`getSecret(name)` returns a `Promise<string>`, so JavaScript must either `await` it inside an async function/IIFE or compose it with `.then(...)`. Do not write resolved values to logs, variables, outputs, exceptions, or activity state. Use the `Secret` expression for simple no-code binding, and use `getSecret` only when a script needs to combine a secret with runtime data.

### Tests

- [test/unit/Elsa.Secrets.UnitTests](../../test/unit/Elsa.Secrets.UnitTests)
- [test/integration/Elsa.JavaScript.IntegrationTests](../../test/integration/Elsa.JavaScript.IntegrationTests)
- [test/integration/Elsa.Activities.IntegrationTests](../../test/integration/Elsa.Activities.IntegrationTests)

Spec: [specs/007-secrets-module/spec.md](../specs/007-secrets-module/spec.md).

## Ingress Rate Limiting

Elsa exposes opt-in ASP.NET Core rate limiting hooks for two ingress surfaces:

- Elsa management API endpoints, through `ApiEndpointOptions.RateLimitingPolicyName` and `UseWorkflowsApiRateLimiting(...)`.
- Public HTTP workflow trigger routes, through `HttpActivityOptions.RateLimitingPolicyName` and `UseWorkflowsRateLimiting(...)`.

The reference server registers disabled-by-default fixed-window policies under `IngressRateLimiting`. Enable them by setting `IngressRateLimiting:Enabled` to `true`, then tune the API and HTTP workflow permit/window values for production traffic. Set `IngressRateLimiting:RegisterReferencePolicies` to `false` when policy names and policies are supplied externally. Custom hosts should register named policies with `services.AddRateLimiter(...)`, map Elsa API endpoints with `MapWorkflowsApi(...)`, apply the Elsa metadata hooks after endpoint routing has selected endpoints and before the rate limiter middleware, and call `app.UseRateLimiter()` once in the host pipeline. The Elsa hooks only attach endpoint metadata; ASP.NET Core validates configured policy names when the rate limiter middleware handles matching requests. Leave the option disabled, omit the policy names in custom hosts, or set the reference-server policy options to empty strings to run without Elsa-provided rate limiting. The reference server only assigns its default policy names when `Enabled` is `true`.

## Security Review Checklist

- Does the endpoint require authentication or a permission?
- Do SignalR hub methods enforce authentication and permission checks on every subscribed method, not only at the hub class level?
- Does mutable API behavior honor read-only mode?
- Does the operation need tenant scoping?
- Are exposed API or HTTP workflow trigger routes protected by appropriate ingress rate limiting?
- Does persistence apply tenant ID filters and saving handlers?
- Are bootstrap credentials only for development or secret-managed environments?
- Does any diagnostic/logging feature expose sensitive data without redaction?
- Do token settings use production-grade signing keys and data protection configuration?
