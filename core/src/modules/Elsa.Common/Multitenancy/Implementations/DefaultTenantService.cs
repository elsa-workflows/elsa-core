using System.Collections.Concurrent;
using Elsa.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Common.Multitenancy;

public class DefaultTenantService(
    IServiceScopeFactory scopeFactory,
    ITenantScopeFactory tenantScopeFactory,
    TenantEventsManager tenantEvents,
    ITenantAccessor tenantAccessor,
    IOptions<TenantActivationOptions> activationOptions) : ITenantService, IAsyncDisposable
{
    private readonly AsyncServiceScope _serviceScope = scopeFactory.CreateAsyncScope();
    private readonly SemaphoreSlim _initializationLock = new(1, 1);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly AsyncLocal<bool> _isActivatingTenant = new();
    private RollbackCancellation _initializationRollbackCancellation = new();
    private volatile ConcurrentDictionary<string, Tenant>? _tenantsDictionary;
    private volatile ConcurrentDictionary<Tenant, TenantScope>? _tenantScopesDictionary;
    private volatile bool _initialized;

    [Obsolete("Use the constructor that accepts TenantActivationOptions instead. Removed in the next major version.")]
    public DefaultTenantService(
        IServiceScopeFactory scopeFactory,
        ITenantScopeFactory tenantScopeFactory,
        TenantEventsManager tenantEvents,
        ITenantAccessor tenantAccessor) : this(scopeFactory, tenantScopeFactory, tenantEvents, tenantAccessor, Options.Create(new TenantActivationOptions()))
    {
    }

    public async ValueTask DisposeAsync()
    {
        await _serviceScope.DisposeAsync();
        _initializationRollbackCancellation.Source.Dispose();
        _initializationLock.Dispose();
    }

    public async Task<Tenant?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        var dictionary = await GetTenantsDictionaryAsync(cancellationToken);
        return dictionary.TryGetValue(id.EmptyIfNull(), out var tenant) ? tenant : null;
    }

    public async Task<Tenant?> FindAsync(TenantFilter filter, CancellationToken cancellationToken = default)
    {
        var dictionary = await GetTenantsDictionaryAsync(cancellationToken);
        return filter.Apply(dictionary.Values.AsQueryable()).FirstOrDefault();
    }

    public async Task<Tenant> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var dictionary = await GetTenantsDictionaryAsync(cancellationToken);
        return dictionary[id.EmptyIfNull()];
    }

    public async Task<Tenant> GetAsync(TenantFilter filter, CancellationToken cancellationToken = default)
    {
        var dictionary = await GetTenantsDictionaryAsync(cancellationToken);
        return filter.Apply(dictionary.Values.AsQueryable()).First();
    }

    public async Task<IEnumerable<Tenant>> ListAsync(CancellationToken cancellationToken = default)
    {
        var dictionary = await GetTenantsDictionaryAsync(cancellationToken);
        return dictionary.Values;
    }

    public async Task<IEnumerable<Tenant>> ListAsync(TenantFilter filter, CancellationToken cancellationToken = default)
    {
        var dictionary = await GetTenantsDictionaryAsync(cancellationToken);
        return filter.Apply(dictionary.Values.AsQueryable());
    }

    public async Task ActivateTenantsAsync(CancellationToken cancellationToken = default)
    {
        await RefreshAsync(cancellationToken);
        await tenantEvents.AllTenantsActivatedAsync(cancellationToken);
    }

    public async Task DeactivateTenantsAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);

        try
        {
            var dictionary = await GetInitializedTenantsDictionaryAsync(cancellationToken);
            var tenants = dictionary.Values.ToArray();

            foreach (var tenant in tenants)
                await UnregisterTenantAsync(tenant, false, cancellationToken);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var currentTenants = await GetInitializedTenantsDictionaryAsync(cancellationToken);
            var currentTenantIds = currentTenants.Keys.ToArray();
            var tenantsFromProvider = await ReadRegistryAsync(scope.ServiceProvider, cancellationToken);
            var newTenants = tenantsFromProvider.Count == 0
                ? new Dictionary<string, Tenant> { [Tenant.DefaultTenantId] = Tenant.Default }
                : tenantsFromProvider.ToDictionary(x => x.Id.EmptyIfNull());
            var newTenantIds = newTenants.Keys.ToArray();
            var removedTenantIds = currentTenantIds.Except(newTenantIds).ToArray();
            var addedTenantIds = newTenantIds.Except(currentTenantIds).ToArray();
            var changedTenantIds = newTenantIds.Intersect(currentTenantIds).Where(x => HasChanged(currentTenants[x], newTenants[x]) || !_tenantScopesDictionary!.ContainsKey(currentTenants[x])).ToArray();

            // The caller's token only applies up to here, where nothing has been changed yet. Once a tenant is deactivated, the swap runs to completion:
            // a cancelled request must not leave a tenant deactivated without its replacement, or dispose a scope whose background tasks are still stopping.
            cancellationToken.ThrowIfCancellationRequested();
            cancellationToken = CancellationToken.None;

            // Create the replacement scopes before anything is deactivated. If one cannot be created, the tenants that are running stay untouched.
            var pendingTenants = await RegisterTenantsAsync(addedTenantIds.Concat(changedTenantIds).Select(x => newTenants[x]));

            foreach (var removedTenantId in removedTenantIds)
            {
                if (currentTenants.TryGetValue(removedTenantId, out var removedTenant))
                    await UnregisterTenantAsync(removedTenant, true, cancellationToken);
            }

            // A tenant that changed under the same ID is deactivated and activated again, so its scope and background tasks see the
            // new name and configuration. It is not reported as deleted and stays resolvable until its replacement activates.
            foreach (var changedTenantId in changedTenantIds)
            {
                await UnregisterTenantAsync(currentTenants[changedTenantId], isDeleted: false, isReplaced: true, cancellationToken);
            }

            await ActivatePendingTenantsAsync(pendingTenants, changedTenantIds.ToDictionary(x => x, x => currentTenants[x]), cancellationToken);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<ConcurrentDictionary<string, Tenant>> GetTenantsDictionaryAsync(CancellationToken cancellationToken)
    {
        var existingDictionary = _tenantsDictionary;

        if (existingDictionary != null)
        {
            if (_initialized || _isActivatingTenant.Value)
                return existingDictionary;

            // Rollback must be able to stop tenant tasks whose lookups are waiting for initialization.
            using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _initializationRollbackCancellation.Token);
            return await InitializeAsync(linkedCancellation.Token);
        }

        return await InitializeAsync(cancellationToken);
    }

    // Only activation handlers may read the early-published dictionary. Other lookups, refresh and deactivation wait for initialization.
    private async Task<ConcurrentDictionary<string, Tenant>> GetInitializedTenantsDictionaryAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
            return _tenantsDictionary!;

        return await InitializeAsync(cancellationToken);
    }

    private async Task<ConcurrentDictionary<string, Tenant>> InitializeAsync(CancellationToken cancellationToken)
    {
        await _initializationLock.WaitAsync(cancellationToken); // Lock to ensure single-threaded initialization
        try
        {
            if (_initialized) // Double-check locking
                return _tenantsDictionary!;

            var tenants = await ReadRegistryAsync(_serviceScope.ServiceProvider, cancellationToken);
            if (tenants.Count == 0)
                tenants = [Tenant.Default];

            var tenantsDictionary = new ConcurrentDictionary<string, Tenant>();

            // Published before activation so a startup task that looks up a tenant from inside activation does not wait
            // for the lock its own activation holds. A tenant becomes visible once its own activation starts.
            _tenantScopesDictionary = new ConcurrentDictionary<Tenant, TenantScope>();
            _tenantsDictionary = tenantsDictionary;

            try
            {
                await ActivatePendingTenantsAsync(await RegisterTenantsAsync(tenants), replacedTenants: null, cancellationToken);
            }
            catch
            {
                // Release lookups started by tenant tasks before waiting for those tasks during rollback.
                await _initializationRollbackCancellation.Source.CancelAsync();

                // Don't stay half-started: deactivate the tenants that did activate and let the next call retry from scratch.
                _isActivatingTenant.Value = true;
                try
                {
                    foreach (var tenant in tenantsDictionary.Values.ToArray())
                        await UnregisterTenantAsync(tenant, false, CancellationToken.None);
                }
                finally
                {
                    _isActivatingTenant.Value = false;
                }

                _tenantsDictionary = null;
                _tenantScopesDictionary = null;
                Interlocked.Exchange(ref _initializationRollbackCancellation, new()).Source.Dispose();
                throw;
            }

            _initialized = true;
            return tenantsDictionary;
        }
        finally
        {
            _initializationLock.Release();
        }
    }

    private async Task<List<Tenant>> ReadRegistryAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        // Request-driven refresh and first lookup must see the same complete registry as host startup.
        using var hostContext = tenantAccessor.PushContext(null);
        var provider = services.GetRequiredService<ITenantsProvider>();
        return (await provider.ListAsync(cancellationToken)).ToList();
    }

    // The provider may return new instances on every call, so only a different tenant ID, name or configuration counts as a change.
    private static bool HasChanged(Tenant current, Tenant updated)
    {
        if (ReferenceEquals(current, updated))
        {
            return false;
        }

        return current.TenantId != updated.TenantId || current.Name != updated.Name || !GetConfigurationValues(current).SequenceEqual(GetConfigurationValues(updated));
    }

    private static IEnumerable<KeyValuePair<string, string?>> GetConfigurationValues(Tenant tenant) =>
        tenant.Configuration.AsEnumerable().OrderBy(x => x.Key, StringComparer.Ordinal);

    private async Task<List<PendingTenant>> RegisterTenantsAsync(IEnumerable<Tenant> tenants)
    {
        var pendingTenants = new List<PendingTenant>();

        _isActivatingTenant.Value = true;
        try
        {
            try
            {
                foreach (var tenant in tenants)
                    pendingTenants.Add(RegisterTenant(tenant));
            }
            catch
            {
                foreach (var pendingTenant in pendingTenants)
                    await DisposePendingScopeAsync(pendingTenant);

                throw;
            }
        }
        finally
        {
            _isActivatingTenant.Value = false;
        }

        return pendingTenants;
    }

    private PendingTenant RegisterTenant(Tenant tenant) => new(tenant, tenantScopeFactory.CreateScope(tenant));

    /// <summary>
    /// Activates the pending tenants in parallel. If an activation fails, only the tenants that completed stay registered.
    /// </summary>
    /// <param name="replacedTenants">
    /// The tenants being replaced, by ID. If a replacement fails to activate, the old tenant is put back in the registry so its ID stays resolvable.
    /// It has no scope or running tasks then, and the next refresh sees the change again and retries.
    /// </param>
    private async Task ActivatePendingTenantsAsync(IReadOnlyList<PendingTenant> pendingTenants, IReadOnlyDictionary<string, Tenant>? replacedTenants, CancellationToken cancellationToken)
    {
        if (pendingTenants.Count == 0)
            return;

        var activatedTenants = new ConcurrentBag<Tenant>();

        try
        {
            var maxDegreeOfParallelism = activationOptions.Value.MaxDegreeOfParallelism;

            var parallelOptions = new ParallelOptions
            {
                // Parallel.ForEachAsync treats -1 as the processor count, not as unlimited.
                MaxDegreeOfParallelism = maxDegreeOfParallelism == -1 ? int.MaxValue : maxDegreeOfParallelism,
                CancellationToken = cancellationToken
            };

            await Parallel.ForEachAsync(pendingTenants, parallelOptions, async (pendingTenant, _) => await ActivateTenantAsync(pendingTenant, activatedTenants, cancellationToken));
        }
        catch
        {
            // A failure does not cancel in-flight activations, and Parallel.ForEachAsync waits for them, so nothing is still running here.
            // Keep the tenants that failed or never started unregistered, so the next refresh retries them.
            _isActivatingTenant.Value = true;
            try
            {
                foreach (var pendingTenant in pendingTenants.Where(x => !activatedTenants.Contains(x.Tenant)))
                {
                    var tenantId = pendingTenant.Tenant.Id.EmptyIfNull();
                    _tenantScopesDictionary!.TryRemove(pendingTenant.Tenant, out _);

                    if (replacedTenants != null && replacedTenants.TryGetValue(tenantId, out var oldTenant))
                    {
                        _tenantsDictionary![tenantId] = oldTenant;
                    }
                    else
                    {
                        _tenantsDictionary!.TryRemove(tenantId, out _);
                    }

                    await DisposePendingScopeAsync(pendingTenant);
                }
            }
            finally
            {
                _isActivatingTenant.Value = false;
            }

            throw;
        }
    }

    private async Task ActivateTenantAsync(PendingTenant pendingTenant, ConcurrentBag<Tenant> activatedTenants, CancellationToken cancellationToken)
    {
        _tenantScopesDictionary![pendingTenant.Tenant] = pendingTenant.Scope;
        _tenantsDictionary![pendingTenant.Tenant.Id.EmptyIfNull()] = pendingTenant.Tenant;

        using (tenantAccessor.PushContext(pendingTenant.Tenant))
        {
            _isActivatingTenant.Value = true;
            try
            {
                await tenantEvents.TenantActivatedAsync(new(pendingTenant.Tenant, pendingTenant.Scope, cancellationToken));
            }
            finally
            {
                _isActivatingTenant.Value = false;
            }
        }

        activatedTenants.Add(pendingTenant.Tenant);
    }

    private Task UnregisterTenantAsync(Tenant tenant, bool isDeleted, CancellationToken cancellationToken = default) =>
        UnregisterTenantAsync(tenant, isDeleted, isReplaced: false, cancellationToken);

    /// <param name="isReplaced">
    /// True when a changed tenant with the same ID is about to be activated in its place. The tenant then stays in the registry, so lookups keep
    /// resolving while its handlers shut down (activation overwrites the entry), and its scope is disposed once they are done.
    /// </param>
    private async Task UnregisterTenantAsync(Tenant tenant, bool isDeleted, bool isReplaced, CancellationToken cancellationToken)
    {
        _tenantScopesDictionary!.TryRemove(tenant, out var scope);

        if (!isReplaced)
        {
            // Remove this exact instance only, so a replacement registered under the same ID is never removed, and do not depend on finding the scope.
            _tenantsDictionary!.TryRemove(new KeyValuePair<string, Tenant>(tenant.Id.EmptyIfNull(), tenant));
        }

        if (scope == null)
        {
            return;
        }

        using (tenantAccessor.PushContext(tenant))
        {
            await tenantEvents.TenantDeactivatedAsync(new(tenant, scope, cancellationToken));

            if (isDeleted)
                await tenantEvents.TenantDeletedAsync(new(tenant, scope, cancellationToken));
        }

        if (isReplaced)
        {
            await DisposeReplacedScopeAsync(tenant, scope);
        }
    }

    // A scope that fails to dispose must not stop the cleanup of the others, or hide the failure that caused the cleanup.
    private async Task DisposePendingScopeAsync(PendingTenant pendingTenant)
    {
        try
        {
            await pendingTenant.Scope.DisposeAsync();
        }
        catch (Exception e)
        {
            _serviceScope.ServiceProvider.GetService<ILogger<DefaultTenantService>>()?.LogError(e, "Failed to dispose the scope of tenant {TenantId} after its registration or activation failed.", pendingTenant.Tenant.Id);
        }
    }

    // A scope that fails to dispose must not stop the refresh: the replacement still has to be registered.
    private async Task DisposeReplacedScopeAsync(Tenant tenant, TenantScope scope)
    {
        try
        {
            await scope.DisposeAsync();
        }
        catch (Exception e)
        {
            _serviceScope.ServiceProvider.GetService<ILogger<DefaultTenantService>>()?.LogError(e, "Failed to dispose the scope of replaced tenant {TenantId}.", tenant.Id);
        }
    }

    private sealed class RollbackCancellation
    {
        public RollbackCancellation() => Token = Source.Token;
        public CancellationTokenSource Source { get; } = new();
        public CancellationToken Token { get; }
    }

    private sealed record PendingTenant(Tenant Tenant, TenantScope Scope);
}
