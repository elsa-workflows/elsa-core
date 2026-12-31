using System.Reflection;
using Elsa.Common;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Common.RecurringTasks;
using Elsa.Mediator.Contracts;
using Elsa.Secrets.Management.Notifications;
using Elsa.Secrets.Management.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Elsa.Secrets.Management.UnitTests;

public class ExpiredSecretsUpdaterTests
{
    [Fact]
    public void UpdateExpiredSecretsRecurringTask_RunsOnceForAllTenants_WithHostLockScope()
    {
        var type = typeof(UpdateExpiredSecretsRecurringTask);

        Assert.NotNull(type.GetCustomAttribute<RunOnceForAllTenantsAttribute>());
        var singleNodeTask = type.GetCustomAttribute<SingleNodeTaskAttribute>();
        Assert.NotNull(singleNodeTask);
        Assert.Equal(SingleNodeTaskScope.Host, singleNodeTask.Scope);
    }

    [Fact]
    public async Task ExecuteAsync_WithSeveralTenants_ExpiresEachTenantsSecretsInItsOwnScope()
    {
        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var tenantAccessor = new DefaultTenantAccessor();
        var tenants = new[]
        {
            new Tenant { Id = "tenant-b", Name = "B" },
            new Tenant { Id = Tenant.DefaultTenantId, Name = "Default" },
            new Tenant { Id = "tenant-a", Name = "A" }
        };
        var tenantService = Substitute.For<ITenantService>();
        tenantService.ListAsync(Arg.Any<CancellationToken>()).Returns(tenants);

        var stores = tenants.ToDictionary(x => x.Id, x =>
        {
            var store = new TestSecretStore(
            [
                CreateSecret(x.Id, $"expired-{x.Id}", SecretStatus.Active, now.AddMinutes(-1)),
                CreateSecret(x.Id, $"future-{x.Id}", SecretStatus.Active, now.AddHours(1)),
                CreateSecret(x.Id, $"revoked-{x.Id}", SecretStatus.Revoked, now.AddMinutes(-1))
            ]);
            return store;
        });
        var outerStore = new TestSecretStore([CreateSecret(Tenant.DefaultTenantId, "outer", SecretStatus.Active, now.AddMinutes(-1))]);
        var notifications = new List<(string TenantId, string SecretName)>();
        var mediator = Substitute.For<IMediator>();
        mediator
            .SendAsync(Arg.Any<INotification>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                if (callInfo.Arg<INotification>() is SecretExpired expired)
                    notifications.Add((tenantAccessor.TenantId, expired.Secret.Name));

                return Task.CompletedTask;
            });
        var factory = new DelegateTenantScopeFactory(tenantAccessor, tenant => new DelegateServiceProvider(type =>
            type == typeof(ISecretStore) ? stores[tenant.Id] :
            type == typeof(IMediator) ? mediator :
            null));
        var updater = new DefaultExpiredSecretsUpdater(outerStore, mediator, new FixedSystemClock(now), tenantService, factory);
        var task = new UpdateExpiredSecretsRecurringTask(updater);

        await task.ExecuteAsync(CancellationToken.None);

        foreach (var tenant in tenants)
        {
            var secrets = stores[tenant.Id].Secrets;
            var expired = Assert.Single(secrets, x => x.Name == $"expired-{tenant.Id}");
            Assert.Equal(SecretStatus.Expired, expired.Status);
            Assert.Equal(now, expired.UpdatedAt);
            Assert.Equal(SecretStatus.Active, Assert.Single(secrets, x => x.Name == $"future-{tenant.Id}").Status);
            Assert.Equal(SecretStatus.Revoked, Assert.Single(secrets, x => x.Name == $"revoked-{tenant.Id}").Status);
        }

        Assert.Equal(SecretStatus.Active, Assert.Single(outerStore.Secrets, x => x.Name == "outer").Status);
        Assert.Equal(
            tenants.Select(x => (x.Id, $"expired-{x.Id}")).OrderBy(x => x.Id, StringComparer.Ordinal),
            notifications.OrderBy(x => x.TenantId, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_WithSharedStore_UpdatesEachSecretUnderItsOwnTenant()
    {
        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var tenantAccessor = new DefaultTenantAccessor();
        var tenants = new[]
        {
            new Tenant { Id = "tenant-b", Name = "B" },
            new Tenant { Id = "tenant-a", Name = "A" }
        };
        var tenantService = Substitute.For<ITenantService>();
        tenantService.ListAsync(Arg.Any<CancellationToken>()).Returns(tenants);

        var updates = new List<(string OwnerTenantId, string ContextTenantId)>();
        var notifications = new List<(string OwnerTenantId, string ContextTenantId)>();
        var sharedStore = new TestSecretStore(
        [
            CreateSecret("tenant-a", "expired-a", SecretStatus.Active, now.AddMinutes(-1)),
            CreateSecret("tenant-b", "expired-b", SecretStatus.Active, now.AddMinutes(-1))
        ], secret =>
        {
            var contextTenantId = tenantAccessor.TenantId;
            Assert.Equal(secret.TenantId, contextTenantId);
            updates.Add((secret.TenantId!, contextTenantId));
        });
        var mediator = Substitute.For<IMediator>();
        mediator
            .SendAsync(Arg.Any<INotification>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                if (callInfo.Arg<INotification>() is SecretExpired expired)
                    notifications.Add((expired.Secret.TenantId!, tenantAccessor.TenantId));

                return Task.CompletedTask;
            });
        var factory = new DelegateTenantScopeFactory(tenantAccessor, _ => new DelegateServiceProvider(type =>
            type == typeof(ISecretStore) ? sharedStore :
            type == typeof(IMediator) ? mediator :
            null));
        var updater = new DefaultExpiredSecretsUpdater(sharedStore, mediator, new FixedSystemClock(now), tenantService, factory);
        var task = new UpdateExpiredSecretsRecurringTask(updater);

        await task.ExecuteAsync(CancellationToken.None);

        Assert.All(sharedStore.Secrets, x => Assert.Equal(SecretStatus.Expired, x.Status));
        Assert.Equal(
            [("tenant-a", "tenant-a"), ("tenant-b", "tenant-b")],
            updates.OrderBy(x => x.OwnerTenantId, StringComparer.Ordinal));
        Assert.Equal(
            [("tenant-a", "tenant-a"), ("tenant-b", "tenant-b")],
            notifications.OrderBy(x => x.OwnerTenantId, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_WithSharedStore_HandlesTenantlessAndAgnosticSecretsUnderDefaultTenant()
    {
        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var tenantAccessor = new DefaultTenantAccessor();
        var tenants = new[]
        {
            new Tenant { Id = "tenant-a", Name = "A" },
            new Tenant { Id = Tenant.DefaultTenantId, Name = "Default" }
        };
        var tenantService = Substitute.For<ITenantService>();
        tenantService.ListAsync(Arg.Any<CancellationToken>()).Returns(tenants);

        var updates = new List<(string SecretName, string? ContextTenantId)>();
        var notifications = new List<(string SecretName, string? ContextTenantId)>();
        var sharedStore = new TestSecretStore(
        [
            CreateSecret(null, "null-tenant", SecretStatus.Active, now.AddMinutes(-1)),
            CreateSecret(Tenant.DefaultTenantId, "default-tenant", SecretStatus.Active, now.AddMinutes(-1)),
            CreateSecret(Tenant.AgnosticTenantId, "agnostic", SecretStatus.Active, now.AddMinutes(-1)),
            CreateSecret("tenant-a", "tenant-a", SecretStatus.Active, now.AddMinutes(-1))
        ], secret => updates.Add((secret.Name, tenantAccessor.TenantId)));
        var mediator = Substitute.For<IMediator>();
        mediator
            .SendAsync(Arg.Any<INotification>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                if (callInfo.Arg<INotification>() is SecretExpired expired)
                    notifications.Add((expired.Secret.Name, tenantAccessor.TenantId));

                return Task.CompletedTask;
            });
        var factory = new DelegateTenantScopeFactory(tenantAccessor, _ => new DelegateServiceProvider(type =>
            type == typeof(ISecretStore) ? sharedStore :
            type == typeof(IMediator) ? mediator :
            null));
        var updater = new DefaultExpiredSecretsUpdater(sharedStore, mediator, new FixedSystemClock(now), tenantService, factory);
        var task = new UpdateExpiredSecretsRecurringTask(updater);

        await task.ExecuteAsync(CancellationToken.None);

        Assert.All(sharedStore.Secrets, x => Assert.Equal(SecretStatus.Expired, x.Status));
        (string SecretName, string? ContextTenantId)[] expected =
        [
            ("null-tenant", Tenant.DefaultTenantId),
            ("default-tenant", Tenant.DefaultTenantId),
            ("agnostic", Tenant.DefaultTenantId),
            ("tenant-a", "tenant-a")
        ];
        Assert.Equal(expected.OrderBy(x => x.SecretName, StringComparer.Ordinal), updates.OrderBy(x => x.SecretName, StringComparer.Ordinal));
        Assert.Equal(expected.OrderBy(x => x.SecretName, StringComparer.Ordinal), notifications.OrderBy(x => x.SecretName, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_WithSharedStore_DoesNotExpireTenantlessSecretInLaterTenantPass()
    {
        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var tenantAccessor = new DefaultTenantAccessor();
        var tenants = new[]
        {
            new Tenant { Id = "tenant-a", Name = "A" },
            new Tenant { Id = Tenant.DefaultTenantId, Name = "Default" }
        };
        var tenantService = Substitute.For<ITenantService>();
        tenantService.ListAsync(Arg.Any<CancellationToken>()).Returns(tenants);

        var updates = new List<(string SecretName, string? ContextTenantId)>();
        var notifications = new List<(string SecretName, string? ContextTenantId)>();
        var sharedStore = new TestSecretStore(
        [
            CreateSecret(null, "null-tenant", SecretStatus.Active, now.AddSeconds(30)),
            CreateSecret(Tenant.DefaultTenantId, "default-tenant", SecretStatus.Active, now.AddSeconds(30)),
            CreateSecret(Tenant.AgnosticTenantId, "agnostic", SecretStatus.Active, now.AddSeconds(30)),
            CreateSecret("tenant-a", "tenant-a", SecretStatus.Active, now.AddSeconds(30))
        ], secret => updates.Add((secret.Name, tenantAccessor.TenantId)));
        var mediator = Substitute.For<IMediator>();
        mediator
            .SendAsync(Arg.Any<INotification>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                if (callInfo.Arg<INotification>() is SecretExpired expired)
                    notifications.Add((expired.Secret.Name, tenantAccessor.TenantId));

                return Task.CompletedTask;
            });
        var factory = new DelegateTenantScopeFactory(tenantAccessor, _ => new DelegateServiceProvider(type =>
            type == typeof(ISecretStore) ? sharedStore :
            type == typeof(IMediator) ? mediator :
            null));
        // The default tenant's pass runs before the secrets expire; the later tenant's pass runs after they do.
        var clock = new SequenceSystemClock(now, now.AddMinutes(1));
        var updater = new DefaultExpiredSecretsUpdater(sharedStore, mediator, clock, tenantService, factory);
        var task = new UpdateExpiredSecretsRecurringTask(updater);

        await task.ExecuteAsync(CancellationToken.None);

        Assert.Equal(SecretStatus.Active, Assert.Single(sharedStore.Secrets, x => x.Name == "null-tenant").Status);
        Assert.Equal(SecretStatus.Active, Assert.Single(sharedStore.Secrets, x => x.Name == "default-tenant").Status);
        Assert.Equal(SecretStatus.Active, Assert.Single(sharedStore.Secrets, x => x.Name == "agnostic").Status);
        Assert.Equal(SecretStatus.Expired, Assert.Single(sharedStore.Secrets, x => x.Name == "tenant-a").Status);
        (string SecretName, string? ContextTenantId)[] expected = [("tenant-a", "tenant-a")];
        Assert.Equal(expected, updates);
        Assert.Equal(expected, notifications);
    }

    [Fact]
    public async Task ExecuteAsync_WithoutTenantServices_UsesAmbientStore()
    {
        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var tenantAccessor = new DefaultTenantAccessor();
        tenantAccessor.PushContext(new() { Id = "tenant-a" });
        var store = new TestSecretStore([CreateSecret(null, "expired", SecretStatus.Active, now.AddMinutes(-1))]);
        var notifications = new List<(string TenantId, string SecretName)>();
        var mediator = Substitute.For<IMediator>();
        mediator
            .SendAsync(Arg.Any<INotification>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                if (callInfo.Arg<INotification>() is SecretExpired expired)
                    notifications.Add((tenantAccessor.TenantId, expired.Secret.Name));

                return Task.CompletedTask;
            });
        var updater = new DefaultExpiredSecretsUpdater(store, mediator, new FixedSystemClock(now));
        var task = new UpdateExpiredSecretsRecurringTask(updater);

        await task.ExecuteAsync(CancellationToken.None);

        var expired = Assert.Single(store.Secrets);
        Assert.Equal(SecretStatus.Expired, expired.Status);
        Assert.Equal(now, expired.UpdatedAt);
        Assert.Equal([("tenant-a", "expired")], notifications);
    }

    private static Secret CreateSecret(string? tenantId, string name, SecretStatus status, DateTimeOffset? expiresAt) => new()
    {
        Id = Guid.NewGuid().ToString(),
        SecretId = Guid.NewGuid().ToString(),
        Name = name,
        EncryptedValue = "encrypted",
        Version = 1,
        IsLatest = true,
        Status = status,
        TenantId = tenantId,
        ExpiresAt = expiresAt
    };

    private sealed class FixedSystemClock(DateTimeOffset now) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private sealed class SequenceSystemClock(params DateTimeOffset[] times) : ISystemClock
    {
        private int _index;

        public DateTimeOffset UtcNow => times[Math.Min(_index++, times.Length - 1)];
    }

    private sealed class TestSecretStore(IEnumerable<Secret> secrets, Action<Secret>? onUpdate = null) : ISecretStore
    {
        private readonly List<Secret> _secrets = secrets.ToList();

        public IReadOnlyList<Secret> Secrets => _secrets;

        public Task<IEnumerable<Secret>> FindManyAsync(SecretFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IEnumerable<Secret>>(filter.Apply(_secrets.AsQueryable()).ToList());

        public Task UpdateAsync(Secret entity, CancellationToken cancellationToken = default)
        {
            onUpdate?.Invoke(entity);
            var index = _secrets.FindIndex(x => x.Id == entity.Id);

            if (index >= 0)
                _secrets[index] = entity;

            return Task.CompletedTask;
        }

        public Task<Page<Secret>> FindManyAsync<TOrderBy>(SecretFilter filter, SecretOrder<TOrderBy> order, PageArgs pageArgs, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Secret?> FindAsync<TOrderBy>(SecretFilter filter, SecretOrder<TOrderBy> order, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task AddAsync(Secret entity, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Secret?> GetAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Secret?> FindAsync(SecretFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IEnumerable<Secret>> ListAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteAsync(Secret entity, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> DeleteManyAsync(SecretFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class DelegateTenantScopeFactory(ITenantAccessor tenantAccessor, Func<Tenant, IServiceProvider> providerFactory) : ITenantScopeFactory
    {
        public TenantScope CreateScope(Tenant? tenant)
        {
            var effectiveTenant = tenant ?? Tenant.Default;
            return new TenantScope(new TestServiceScope(providerFactory(effectiveTenant)), tenantAccessor, tenant);
        }

        private sealed class TestServiceScope(IServiceProvider serviceProvider) : IServiceScope
        {
            public IServiceProvider ServiceProvider { get; } = serviceProvider;
            public void Dispose() { }
        }
    }

    private sealed class DelegateServiceProvider(Func<Type, object?> resolve) : IServiceProvider
    {
        public object? GetService(Type serviceType) => resolve(serviceType);
    }
}

