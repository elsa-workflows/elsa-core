# Elsa.Identity

## JWT Signing Key Configuration

Identity token signing requires a secure random key. Configure it through environment variables or a secrets manager and keep it out of committed appsettings files.

- Code-first hosts using `Identity:Tokens` should set `Identity__Tokens__SigningKey`.
- Shell-based hosts should set the shell feature path, for example `CShells__Shells__Default__Features__Identity__SigningKey`.
- Production startup rejects missing keys, keys shorter than 32 ASCII characters, and known public defaults. Known public defaults are tolerated only in the explicit `Development` or `Demo` environments.

## Default Admin User Bootstrap

Elsa supports bootstrapping an initial admin role and user through the `DefaultAdminUser` feature.

This is the recommended way to initialize identity access. Identity management endpoints are authorized by their own permissions. Elsa 3.9 removed the `SecurityRoot` policy and the localhost permission grant ([#8003](https://github.com/elsa-workflows/elsa-core/pull/8003)), so a fresh instance has no network-position shortcut. Configure a seeded administrator (below) or an [admin API key](#admin-api-key-bootstrap) instead. See [the authorization migration guide](../../../docs/migrations/authorization-model.md#the-securityroot-policy-and-the-localhost-grant-are-gone) for the full list of removed types and toggles.

See `docs/adr/0010-default-admin-user-bootstrap-for-initial-identity-access.md` for the architectural decision.

### New shell functionality (recommended)

When using shell-based configuration (`CShells`), configure the `DefaultAdminUser` shell feature.

Example (`appsettings.json`):

```json
{
  "CShells": {
    "Shells": [
      {
        "Name": "Default",
        "Features": {
          "Identity": {},
          "DefaultAuthentication": {},
          "DefaultAdminUser": {
            "AdminUserName": "admin",
            "AdminPassword": "REPLACE_WITH_SECURE_BOOTSTRAP_PASSWORD",
            "AdminRoleName": "admin",
            "AdminRolePermissions": ["*"]
          }
        }
      }
    ]
  }
}
```

This maps to `Elsa.Identity.ShellFeatures.DefaultAdminUserFeature` and configures `DefaultAdminUserOptions` at startup.

### Legacy feature system (code-first)

When using the legacy feature system (module configuration in code), call `UseDefaultAdmin` while configuring `Identity`.

```csharp
services.AddElsa(elsa =>
{
    elsa
        .UseIdentity(identity =>
        {
            identity.TokenOptions += options =>
            {
                options.SigningKey = builder.Configuration.GetRequiredSection("Identity:Tokens")["SigningKey"]!;
            };

            identity.UseDefaultAdmin(admin => admin
                .WithAdminUserName("admin")
                .WithAdminPassword("REPLACE_WITH_SECURE_BOOTSTRAP_PASSWORD")
                .WithAdminRoleName("admin")
                .WithAdminRolePermissions(new List<string> { "*" }));
        })
        .UseDefaultAuthentication();
});
```

You can also use the shorthand overload:

```csharp
identity.UseDefaultAdmin("admin", "REPLACE_WITH_SECURE_BOOTSTRAP_PASSWORD", "admin", new List<string> { "*" });
```

### Options

Both configuration styles set `Elsa.Identity.Options.DefaultAdminUserOptions`:

| Option | Default | Notes |
| --- | --- | --- |
| `AdminUserName` | `""` | Required to create the user. |
| `AdminPassword` | `""` | Required to create the user. Leading and trailing whitespace is trimmed before hashing. Elsa enforces no length or complexity rules, so choose a strong value. |
| `AdminRoleName` | `"admin"` | The admin role's name. A new admin role gets a generated id; see the operational notes. If it is blank, nothing is created. |
| `AdminRolePermissions` | `["*"]` | Permissions granted to the admin role. |

Code-first hosts do not bind a `DefaultAdminUser` configuration section automatically. Read the values from your own configuration or secret store and pass them to `UseDefaultAdmin`.

### Operational notes

- The initializer runs as a background task when each tenant is activated, and running it again is safe.
- Each tenant gets its own admin role and user, including tenants that share one store and the same `AdminRoleName` (the default `admin` included), provided the store keeps role and user names unique per tenant rather than store-wide. The in-memory, EF Core and Dapper stores do; MongoDB does for roles but not yet for users (see below). The initializer only looks at roles the current tenant owns; tenant-agnostic roles are skipped, so it never adds permissions to a role every tenant shares. It reuses the role whose id is `AdminRoleName`, which is what earlier versions created, or else the role named `AdminRoleName`. If there is neither, it creates the role with a generated id and gives the admin user that id. Existing roles, and the users and applications that reference them, are left as they are. Because a newly created admin role's id is generated, look it up with `GET /identity/roles` instead of assuming it is `admin`. The MongoDB and Dapper stores published from `src/extensions` include the matching changes: Dapper resolves role references by id, refuses to save over another tenant's role, and adds a unique `Roles (TenantId, Name)` index through its `Elsa:Identity:V3.10` migration, and MongoDB replaces its store-wide unique role name index (`Name_1`) with a per-tenant one at startup. MongoDB only drops `Name_1` automatically: if the role collection has a store-wide unique `Name` index under another name, startup keeps it and logs a warning naming it, and role names stay unique across tenants until you drop that index. MongoDB still keeps user and application names unique across the whole store, so a second tenant sharing a MongoDB store still gets no seeded admin user with the same user name; that is tracked separately ([#8617](https://github.com/elsa-workflows/elsa-core/issues/8617)).
- Roles created with `POST /identity/roles` without an `id` also get a generated id instead of one derived from the name. A role name only has to be unique within its tenant, compared ignoring case. The in-memory, EF Core, Dapper and MongoDB stores all allow the same role name in different tenants (on MongoDB, once any custom store-wide unique `Name` index reported at startup is dropped), but on MongoDB a second tenant's same-named user, including the seeded admin user, is still rejected (see above).
- Whenever the initializer does create the user, for example on first startup or after the user was deleted, it uses the currently configured `AdminPassword`. If you rotate a seeded admin's password, update or remove the bootstrap password too, or a later run can recreate the user with the old one.
- If the role already exists, any configured permissions it lacks are added. Existing permissions are never removed.
- If a user with `AdminUserName` already exists, it is left unchanged. Changing `AdminPassword` later does not change the stored password, so rotate the password with `PUT /identity/users/{id}`.
- If `AdminUserName` or `AdminPassword` is empty, the role is still created or updated, but user creation is skipped with a warning.
- Do not keep development defaults in production, and prefer environment variables or a secret manager for admin credentials.
- Startup logs an error when no recognized sign-in path is configured and the user store is empty. A recognized path is a configuration-backed user with a name, password hash and salt while the configuration-based user provider is the active provider (`UsersOptions`. The elsa-server template binds `Identity:Users` only with the static feature model; the shell feature model uses the store-based provider and does not bind that section); an admin user name and password while the admin user provider is the active provider (`AdminUserProviderOptions`, the `Identity:AdminUser` section the server host binds); a seeded administrator (`AdminUserName` and `AdminPassword`); or an admin API key. Options that remain after `UseStoreBasedUserProvider()` do not count, and a configuration user with no password hash or salt does not count. When the same name appears more than once, a tenant-owned entry is checked ahead of a tenant-agnostic (`*`) entry, then configuration order among entries of the same rank. A later duplicate with a password hash and salt does not count when the entry login would select lacks credentials. A store that already contains users is outside this check, including when those users have no local credentials and external authentication is unavailable. The error names the seeded-admin and API-key options. Until one of these paths is in place, unauthenticated requests to permission-protected management endpoints get 401, and authenticated callers without the required permission get 403.

## Admin API Key Bootstrap

You can also bootstrap with the built-in `AdminApiKeyProvider`. It accepts one explicitly configured key and is disabled unless you configure one. Requests send the key as `Authorization: ApiKey <key>`.

- Shell-based hosts set `AdminApiKey` on the `DefaultAuthentication` shell feature. The key gets `*` permissions and the owner name `admin`. `UseDevelopmentAdminApiKey: true` instead enables the all-zero development key (`00000000-0000-0000-0000-000000000000`), and it takes precedence over `AdminApiKey`. Never enable it outside local development.
- Code-first hosts call `UseAdminApiKey(key)` on `DefaultAuthenticationFeature`, for example `elsa.UseDefaultAuthentication(auth => auth.UseAdminApiKey(apiKey))`. `UseAdminApiKey(options => ...)` configures `AdminApiKeyOptions` directly: `ApiKey`, `OwnerName` (default `admin`) and `Permissions` (default `["*"]`). `UseDevelopmentAdminApiKey()` enables the all-zero development key.

Enabling the admin API key replaces the default, application-based `DefaultApiKeyProvider`. While it is enabled, API keys issued to applications through `/identity/applications` are not accepted. Treat the admin key as a bootstrap or break-glass credential: create users, roles and applications with it, then turn it off.

Tenant registry operations require both the relevant `tenants` permission and a trusted host administrator claim. The configured admin API key carries host authority. A deployment that uses a custom authentication scheme can issue `elsa:host_administrator` with the value `true` to host operators. Tenant-bound credentials and wildcard permissions inside a tenant cannot confer host authority. Tenant IDs and ownership are immutable, and the default tenant cannot be deleted through the registry API.

Tenant API responses contain directory metadata and an empty configuration object. Configuration supplied in create and update requests is write-only. Omit configuration during a metadata update to preserve the stored values, or supply an explicit configuration object to replace them.

Turning it off:

- Code-first hosts: delete the `UseAdminApiKey(...)` or `UseDevelopmentAdminApiKey()` call, or switch back with `UseApiKeyAuthorization<DefaultApiKeyProvider>()`. Do not use `UseAdminApiKey("")`: it keeps the admin provider active, and that provider then rejects every API key.
- Shell-based hosts: clear `AdminApiKey` and leave `UseDevelopmentAdminApiKey` off. This restores `DefaultApiKeyProvider`.

An application API key authenticates in the tenant recorded on the application. A stored application in a named tenant needs a matching request hint, such as a tenant header enabled in the resolver pipeline, or an existing tenant context for credential lookup. A configured key can identify its tenant directly. Tenant-bound requests require a registered tenant and compatible request hints, including in deployments that otherwise allow default fallback.

## Secret Hashing

New identity passwords, client secrets, and API keys are hashed with PBKDF2-SHA256 using 600,000 iterations, a per-record salt, and version metadata. Existing legacy SHA-256 hashes remain valid and are upgraded opportunistically after a successful user login or API-key validation.

## Local password attempt limits

The built-in credentials validator shares a failure budget across direct and broker-local sign-in. The default limits are 10 failed or concurrent attempts per tenant and username, and 100 per server-observed source address, in a one-minute window. The process tracks at most 4,096 accounts and 4,096 sources per window. After a limit is reached, the route returns its ordinary invalid-credentials response. Successful validation releases its own reservation.

Configure `LocalPasswordAttemptOptions` in code-first hosts or `Identity:LocalPasswordAttempts` in shell hosts. A multi-node deployment that needs one shared budget should register a distributed `ILocalPasswordAttemptLimiter` before enabling Identity, or apply equivalent limits across both routes at a trusted ingress. Custom credentials validators and direct callers that construct the validator themselves must opt into the shared limiter or provide equivalent protection. When using a reverse proxy, configure ASP.NET Core forwarded headers to trust only the intended proxies so the server-observed source address represents the caller.

## External Authentication Compatibility

External Authentication is additive to Elsa Identity:

- Existing `/identity/login`, `/identity/refresh-token` and `/identity/logout` contracts remain the direct local-credential flow. `POST /identity/logout` revokes the sign-in session of the refresh token in its body; see [Signing Out](../../../docs/wiki/identity-tenancy-security.md#signing-out).
- The optional broker exposes separate local and external completion endpoints that return a short-lived, PKCE-bound authorization code before issuing Elsa credentials.
- Externally provisioned users may have no local password hash or salt. Such users fail direct local login with the same public result as any other invalid credential.
- Elsa remains the issuer of access tokens and the authority for their `permissions` claim, regardless of how the user authenticated.

See [the External Authentication migration guide](../../../docs/migrations/external-authentication.md) before changing a Studio host from direct OpenID Connect to brokered mode.
