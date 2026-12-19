# Expired secrets task runs once for all tenants

**Behavior change.** `UpdateExpiredSecretsRecurringTask` runs once per cycle for all tenants instead of once per tenant.

## Recurring task

- `UpdateExpiredSecretsRecurringTask` is now `[RunOnceForAllTenants]`. It keeps `[SingleNodeTask(SingleNodeTaskScope.Host)]`, so only one node expires secrets per cycle and no other tenant's run queues behind the host lock.
- The default `IExpiredSecretsUpdater` scans every active tenant in its own tenant scope. A tenant-scoped secret store sees only that tenant's secrets; a shared store that returns several tenants' records has each record updated and notified under its owning tenant. Secrets with a null, empty or `*` tenant id are handled once, under the default tenant or the lowest active tenant id when there is no default tenant.
- A custom `IExpiredSecretsUpdater` is now called once per cycle under one tenant instead of once per tenant. It must scan all tenants itself, for example through `ITenantService` and `ITenantScopeFactory`.
- A custom `ISecretStore` resolved inside a tenant scope should honor tenant scoping. If it returns records of several tenants, the updater updates each tenant's records during that tenant's pass.
- Other host-scoped single-node recurring tasks should also be marked `[RunOnceForAllTenants]` unless every tenant's run is expected to queue on the shared host lock.
