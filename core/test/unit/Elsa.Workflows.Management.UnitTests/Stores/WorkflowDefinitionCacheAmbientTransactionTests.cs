using System.Collections.Concurrent;
using System.Transactions;
using Elsa.Caching;
using Elsa.Caching.Options;
using Elsa.Caching.Services;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Management.Stores;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using NSubstitute;

namespace Elsa.Workflows.Management.UnitTests.Stores;

/// <summary>
/// The workflow definition caches are shared by every caller. Inside a caller's ambient transaction, a read can see
/// uncommitted writes, and a read by another caller before the commit can cache the previous version.
/// </summary>
public class WorkflowDefinitionCacheAmbientTransactionTests
{
    private const string DefinitionId = "definition";
    private static readonly WorkflowDefinitionFilter Filter = new() { DefinitionId = DefinitionId, VersionOptions = VersionOptions.Latest };

    private readonly ICacheManager _cache = new CacheManager(
        new MemoryCache(new MemoryCacheOptions()),
        new ChangeTokenSignaler(new ChangeTokenSignalInvoker()),
        Microsoft.Extensions.Options.Options.Create(new CachingOptions()));

    private readonly ITenantAccessor _tenantAccessor = Substitute.For<ITenantAccessor>();
    private readonly IHasher _hasher = Substitute.For<IHasher>();
    private WorkflowDefinition _visible = Version("v1");

    public WorkflowDefinitionCacheAmbientTransactionTests()
    {
        _tenantAccessor.TenantId.Returns("");
        _hasher.Hash(Arg.Any<object?[]>()).Returns(callInfo => string.Join("|", callInfo.Arg<object?[]>().Select(value => value?.GetHashCode())));
    }

    [Fact]
    public async Task Store_ReadOnlyTransaction_UsesCache()
    {
        var inner = CreateInnerStore();
        var store = CreateStore(inner);
        using var scope = Ambient();
        await store.FindAsync(Filter);
        await store.FindAsync(Filter);
        await inner.Received(1).FindAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>());
        scope.Complete();
    }

    [Fact]
    public async Task Store_ReadOnlyTransaction_ReusesSharedEntry()
    {
        var inner = CreateInnerStore();
        var store = CreateStore(inner);
        await store.FindAsync(Filter);

        using var scope = Ambient();
        await store.FindAsync(Filter);
        await inner.Received(1).FindAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>());
        scope.Complete();
    }

    [Fact]
    public async Task RepeatableRead_AfterConcurrentCommit_DoesNotRepopulateSharedCachesFromSnapshot()
    {
        var store = CreateStore();
        var service = CreateDefinitionService(out var cacheManager);
        var options = new TransactionOptions { IsolationLevel = IsolationLevel.RepeatableRead };
        using (var reader = new TransactionScope(TransactionScopeOption.RequiresNew, options, TransactionScopeAsyncFlowOption.Enabled))
        {
            Assert.Equal("v1", (await store.FindAsync(Filter))!.Id);
            Assert.Equal("v1", (await service.FindWorkflowDefinitionAsync(DefinitionId, VersionOptions.Latest))!.Id);

            using (var writer = new TransactionScope(TransactionScopeOption.RequiresNew, TransactionScopeAsyncFlowOption.Enabled))
            {
                await store.SaveAsync(Version("v2"));
                await cacheManager.EvictWorkflowDefinitionAsync(DefinitionId);
                writer.Complete();
            }

            // The reader's snapshot still exposes v1 after the independent writer commits.
            Assert.Equal("v1", (await store.FindAsync(Filter))!.Id);
            Assert.Equal("v1", (await service.FindWorkflowDefinitionAsync(DefinitionId, VersionOptions.Latest))!.Id);
            reader.Complete();
        }

        _visible = Version("v2");
        Assert.Equal("v2", (await store.FindAsync(Filter))!.Id);
        Assert.Equal("v2", (await service.FindWorkflowDefinitionAsync(DefinitionId, VersionOptions.Latest))!.Id);
    }

    [Fact]
    public async Task Store_ReadStartedBeforeWrite_DoesNotExposeDraftAfterRollback()
    {
        var cache = new TestCacheManager(_cache);
        var store = new CachingWorkflowDefinitionStore(CreateInnerStore(), cache, _hasher, _tenantAccessor);
        using (Ambient())
        {
            // Interleave the write between the bypass check and acquisition of the cache token.
            cache.BeforeLookup = async () => await store.SaveAsync(Version("draft"));
            _visible = Version("draft");
            Assert.Equal("draft", (await store.FindAsync(Filter))!.Id);
        }

        _visible = Version("v1");
        Assert.Equal("v1", (await store.FindAsync(Filter))!.Id);
    }

    [Fact]
    public async Task Store_ReadInsideAmbientTransaction_IsNotServedAfterRollback()
    {
        var inner = CreateInnerStore();
        var store = CreateStore(inner);

        using (Ambient())
        {
            await store.SaveAsync(Version("draft"));
            using (Suppressed())
                Assert.Equal("v1", (await store.FindAsync(Filter))!.Id);

            _visible = Version("draft");
            using var clone = Transaction.Current!.Clone();
            using var nested = new TransactionScope(clone, TransactionScopeAsyncFlowOption.Enabled);
            Assert.Equal("draft", (await store.FindAsync(Filter))!.Id);
            nested.Complete();
        }

        _visible = Version("v1");
        Assert.Equal("v1", (await store.FindAsync(Filter))!.Id);
        await inner.Received(3).FindAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Store_WriteInsideAmbientTransaction_InvalidatesAgainAfterCommit()
    {
        var inner = CreateInnerStore();
        var store = CreateStore(inner);
        await store.FindAsync(Filter);

        using (var scope = Ambient())
        {
            inner.TryUpdateLatestAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<Func<WorkflowDefinition, bool>>(), Arg.Any<Func<WorkflowDefinition, WorkflowDefinition>>(), Arg.Any<CancellationToken>())
                .Returns(WorkflowDefinitionUpdateResult.Updated(Version("v2")));
            await store.TryUpdateLatestAsync(Filter, _ => true, current => current);

            // Another caller reads before the commit and caches the committed version.
            using (Suppressed())
                Assert.Equal("v1", (await store.FindAsync(Filter))!.Id);

            scope.Complete();
        }

        _visible = Version("v2");
        Assert.Equal("v2", (await store.FindAsync(Filter))!.Id);
        _visible = Version("v3");
        Assert.Equal("v2", (await store.FindAsync(Filter))!.Id);
    }

    [Fact]
    public async Task Store_FailedImmediateInvalidation_IsRepeatedAfterCommit()
    {
        var inner = CreateInnerStore();
        var cache = new TestCacheManager(_cache) { FailuresLeft = 1 };
        var store = new CachingWorkflowDefinitionStore(inner, cache, _hasher, _tenantAccessor);
        await store.FindAsync(Filter);

        using (var scope = Ambient())
        {
            inner.TryUpdateLatestAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<Func<WorkflowDefinition, bool>>(), Arg.Any<Func<WorkflowDefinition, WorkflowDefinition>>(), Arg.Any<CancellationToken>())
                .Returns(WorkflowDefinitionUpdateResult.Updated(Version("v2")));

            // The write succeeds, but the immediate invalidation fails. The caller handles that and commits.
            await Assert.ThrowsAsync<OperationCanceledException>(() => store.TryUpdateLatestAsync(Filter, _ => true, current => current));
            scope.Complete();
        }

        _visible = Version("v2");
        Assert.Equal("v2", (await store.FindAsync(Filter))!.Id);
    }

    [Fact]
    public async Task DefinitionService_FailedImmediateEviction_IsRepeatedAfterCommit()
    {
        var cache = new TestCacheManager(_cache);
        var cacheManager = new WorkflowDefinitionCacheManager(cache, _hasher, _tenantAccessor);
        var service = CreateDefinitionService(cacheManager);
        await service.FindWorkflowDefinitionAsync(DefinitionId, VersionOptions.Latest);

        using (var scope = Ambient())
        {
            cache.FailuresLeft = 1;
            await Assert.ThrowsAsync<OperationCanceledException>(() => cacheManager.EvictWorkflowDefinitionAsync(DefinitionId));
            scope.Complete();
        }

        _visible = Version("v2");
        Assert.Equal("v2", (await service.FindWorkflowDefinitionAsync(DefinitionId, VersionOptions.Latest))!.Id);
    }

    [Fact]
    public async Task DependencyInjection_UsesTheConstructorsThatTakeALogger()
    {
        var logs = new CapturingLoggerProvider();
        var cache = new TestCacheManager(_cache);
        await using var services = new ServiceCollection()
            .AddLogging(logging => logging.AddProvider(logs))
            .AddSingleton<ICacheManager>(cache)
            .AddSingleton(_hasher)
            .AddSingleton(_tenantAccessor)
            .AddSingleton(CreateInnerStore())
            .Decorate<IWorkflowDefinitionStore, CachingWorkflowDefinitionStore>()
            .AddSingleton<IWorkflowDefinitionCacheManager, WorkflowDefinitionCacheManager>()
            .BuildServiceProvider();
        var store = services.GetRequiredService<IWorkflowDefinitionStore>();
        var cacheManager = services.GetRequiredService<IWorkflowDefinitionCacheManager>();

        using (var scope = Ambient())
        {
            await store.SaveAsync(Version("v2"));
            await cacheManager.EvictWorkflowDefinitionAsync(DefinitionId);

            // Only the invalidations after the commit fail, so they can only be reported through the logger.
            cache.FailuresLeft = 2;
            scope.Complete();
        }

        Assert.Equal(2, logs.Warnings.Count);
        Assert.Contains(typeof(CachingWorkflowDefinitionStore).FullName, logs.Warnings);
        Assert.Contains(typeof(WorkflowDefinitionCacheManager).FullName, logs.Warnings);
    }

    [Fact]
    public async Task DefinitionService_ReadInsideAmbientTransaction_IsNotServedAfterRollback()
    {
        var service = CreateDefinitionService(out var cacheManager);

        using (Ambient())
        {
            await cacheManager.EvictWorkflowDefinitionAsync(DefinitionId);
            _visible = Version("draft");
            Assert.Equal("draft", (await service.FindWorkflowDefinitionAsync(DefinitionId, VersionOptions.Latest))!.Id);
        }

        _visible = Version("v1");
        Assert.Equal("v1", (await service.FindWorkflowDefinitionAsync(DefinitionId, VersionOptions.Latest))!.Id);
    }

    [Fact]
    public async Task DefinitionService_EvictionInsideAmbientTransaction_IsRepeatedAfterCommit()
    {
        var service = CreateDefinitionService(out var cacheManager);
        await service.FindWorkflowDefinitionAsync(DefinitionId, VersionOptions.Latest);

        using (var scope = Ambient())
        {
            await cacheManager.EvictWorkflowDefinitionAsync(DefinitionId);

            using (Suppressed())
                Assert.Equal("v1", (await service.FindWorkflowDefinitionAsync(DefinitionId, VersionOptions.Latest))!.Id);

            scope.Complete();
        }

        _visible = Version("v2");
        Assert.Equal("v2", (await service.FindWorkflowDefinitionAsync(DefinitionId, VersionOptions.Latest))!.Id);
    }

    private static TransactionScope Ambient() => new(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled);

    private static TransactionScope Suppressed() => new(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);

    private static WorkflowDefinition Version(string id) => new() { Id = id, DefinitionId = DefinitionId, MaterializerName = "Json", IsLatest = true };

    private IWorkflowDefinitionStore CreateInnerStore()
    {
        var inner = Substitute.For<IWorkflowDefinitionStore>();
        inner.FindAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()).Returns(_ => _visible);
        return inner;
    }

    private CachingWorkflowDefinitionStore CreateStore(IWorkflowDefinitionStore? inner = null) =>
        new(inner ?? CreateInnerStore(), _cache, _hasher, _tenantAccessor, NullLogger<CachingWorkflowDefinitionStore>.Instance);

    private CachingWorkflowDefinitionService CreateDefinitionService(out WorkflowDefinitionCacheManager cacheManager)
    {
        cacheManager = new WorkflowDefinitionCacheManager(_cache, _hasher, _tenantAccessor, NullLogger<WorkflowDefinitionCacheManager>.Instance);
        return CreateDefinitionService(cacheManager);
    }

    private CachingWorkflowDefinitionService CreateDefinitionService(IWorkflowDefinitionCacheManager cacheManager)
    {
        var decorated = Substitute.For<IWorkflowDefinitionService>();
        decorated.FindWorkflowDefinitionAsync(DefinitionId, Arg.Any<VersionOptions>(), Arg.Any<CancellationToken>()).Returns(_ => _visible);
        return new(decorated, cacheManager, Substitute.For<IWorkflowDefinitionStore>(), Substitute.For<IMaterializerRegistry>());
    }

    private sealed class TestCacheManager(ICacheManager inner) : ICacheManager
    {
        public Func<Task>? BeforeLookup { get; set; }
        public int FailuresLeft { get; set; }
        public IOptions<CachingOptions> CachingOptions => inner.CachingOptions;
        public IChangeToken GetToken(string key) => inner.GetToken(key);
        public async Task<TItem?> FindOrCreateAsync<TItem>(object key, Func<ICacheEntry, Task<TItem>> factory)
        {
            if (BeforeLookup is { } beforeLookup)
            {
                BeforeLookup = null;
                await beforeLookup();
            }

            return await inner.FindOrCreateAsync(key, factory);
        }

        public Task<TItem> GetOrCreateAsync<TItem>(object key, Func<ICacheEntry, Task<TItem>> factory) => inner.GetOrCreateAsync(key, factory);

        public ValueTask TriggerTokenAsync(string key, CancellationToken cancellationToken = default)
        {
            if (FailuresLeft <= 0)
                return inner.TriggerTokenAsync(key, cancellationToken);

            FailuresLeft--;
            throw new OperationCanceledException();
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Warnings { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);
        public void Dispose() { }

        private sealed class Logger(CapturingLoggerProvider provider, string categoryName) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Warning)
                    provider.Warnings.Enqueue(categoryName);
            }
        }
    }
}
