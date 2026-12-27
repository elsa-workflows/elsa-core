using Elsa.Caching;
using Elsa.Caching.Options;
using Elsa.Caching.Services;
using Elsa.Common.Multitenancy;
using Elsa.Http.Services;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime.Entities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Elsa.Http.UnitTests.Services;

public class HttpWorkflowsCacheManagerTests
{
    private readonly CacheManager _cache = new(
        new MemoryCache(new MemoryCacheOptions()),
        new ChangeTokenSignaler(new ChangeTokenSignalInvoker()),
        Microsoft.Extensions.Options.Options.Create(new CachingOptions()));
    private readonly ITenantAccessor _tenantAccessor = Substitute.For<ITenantAccessor>();
    private readonly ITenantsProvider _tenantsProvider = Substitute.For<ITenantsProvider>();
    private readonly HttpWorkflowsCacheManager _manager;

    public HttpWorkflowsCacheManagerTests()
    {
        var services = new ServiceCollection().AddScoped(_ => _tenantsProvider).BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _manager = new(_cache, Substitute.For<IHasher>(), _tenantAccessor, services.GetRequiredService<IServiceScopeFactory>());
    }

    [Fact]
    public async Task Evictions_InvalidateCurrentTenantAndSharedTokens_WithoutInvalidatingOtherPrivateTokens()
    {
        _tenantAccessor.TenantId.Returns("tenant-a");
        var tenantAWorkflowToken = _cache.GetToken(_manager.GetWorkflowChangeTokenKey("definition"));
        var tenantATriggerToken = _cache.GetToken(_manager.GetTriggerChangeTokenKey("bookmark"));
        var sharedToken = _cache.GetToken(HttpWorkflowsCacheManager.SharedChangeTokenKey);

        _tenantAccessor.TenantId.Returns("tenant-b");
        var tenantBWorkflowToken = _cache.GetToken(_manager.GetWorkflowChangeTokenKey("definition"));
        var tenantBTriggerToken = _cache.GetToken(_manager.GetTriggerChangeTokenKey("bookmark"));

        _tenantAccessor.TenantId.Returns("tenant-a");
        await _manager.EvictWorkflowAsync("definition");
        await _manager.EvictTriggerAsync("bookmark");

        Assert.True(tenantAWorkflowToken.HasChanged);
        Assert.True(tenantATriggerToken.HasChanged);
        Assert.True(sharedToken.HasChanged);
        Assert.False(tenantBWorkflowToken.HasChanged);
        Assert.False(tenantBTriggerToken.HasChanged);
    }

    [Fact]
    public async Task Eviction_WithoutAmbientTenant_InvalidatesAllKnownTenants()
    {
        _tenantsProvider.ListAsync().Returns([
            new Tenant { Id = "tenant-a" },
            new Tenant { Id = "tenant-b" }
        ]);
        var defaultToken = _cache.GetToken(_manager.GetWorkflowChangeTokenKey("definition"));

        _tenantAccessor.TenantId.Returns("tenant-a");
        var tenantAToken = _cache.GetToken(_manager.GetWorkflowChangeTokenKey("definition"));
        _tenantAccessor.TenantId.Returns("tenant-b");
        var tenantBToken = _cache.GetToken(_manager.GetWorkflowChangeTokenKey("definition"));

        _tenantAccessor.TenantId.Returns((string?)null);
        await _manager.EvictWorkflowAsync("definition");

        Assert.True(defaultToken.HasChanged);
        Assert.True(tenantAToken.HasChanged);
        Assert.True(tenantBToken.HasChanged);
    }

    [Fact]
    public async Task Eviction_WithDefaultTenant_DoesNotInvalidateOtherPrivateTokens()
    {
        _tenantAccessor.TenantId.Returns("tenant-a");
        var tenantAToken = _cache.GetToken(_manager.GetWorkflowChangeTokenKey("definition"));

        _tenantAccessor.Tenant.Returns(Tenant.Default);
        _tenantAccessor.TenantId.Returns(Tenant.DefaultTenantId);
        await _manager.EvictWorkflowAsync("definition");

        Assert.False(tenantAToken.HasChanged);
        await _tenantsProvider.DidNotReceive().ListAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SharedWorkflowLookup_IsInvalidatedAcrossTenants()
    {
        var workflow = new Workflow
        {
            Identity = new("definition", 1, "version", Tenant.AgnosticTenantId)
        };
        var graph = new WorkflowGraph(workflow, new ActivityNode(workflow, string.Empty), []);
        var decorated = Substitute.For<IHttpWorkflowLookupService>();
        decorated.FindWorkflowAsync("bookmark").Returns(new HttpWorkflowLookupResult(graph, []));
        var lookup = new CachingHttpWorkflowLookupService(decorated, _manager, _tenantAccessor);
        _tenantAccessor.TenantId.Returns("tenant-b");
        _tenantAccessor.Tenant.Returns(new Tenant { Id = "tenant-b" });

        await lookup.FindWorkflowAsync("bookmark");
        await lookup.FindWorkflowAsync("bookmark");
        await decorated.Received(1).FindWorkflowAsync("bookmark");

        _tenantAccessor.TenantId.Returns("tenant-a");
        _tenantAccessor.Tenant.Returns(new Tenant { Id = "tenant-a" });
        await _manager.EvictWorkflowAsync("definition");

        _tenantAccessor.TenantId.Returns("tenant-b");
        _tenantAccessor.Tenant.Returns(new Tenant { Id = "tenant-b" });
        await lookup.FindWorkflowAsync("bookmark");

        await decorated.Received(2).FindWorkflowAsync("bookmark");
    }

    [Fact]
    public async Task SharedTriggerConflictLookup_IsInvalidatedAcrossTenants()
    {
        var result = new HttpWorkflowLookupResult(null, [new StoredTrigger { TenantId = Tenant.AgnosticTenantId }]);
        var decorated = Substitute.For<IHttpWorkflowLookupService>();
        decorated.FindWorkflowAsync("bookmark").Returns(result);
        var lookup = new CachingHttpWorkflowLookupService(decorated, _manager, _tenantAccessor);
        _tenantAccessor.Tenant.Returns(new Tenant { Id = "tenant-b" });
        _tenantAccessor.TenantId.Returns("tenant-b");
        await lookup.FindWorkflowAsync("bookmark");

        _tenantAccessor.Tenant.Returns(new Tenant { Id = "tenant-a" });
        _tenantAccessor.TenantId.Returns("tenant-a");
        await _manager.EvictTriggerAsync("bookmark");

        _tenantAccessor.Tenant.Returns(new Tenant { Id = "tenant-b" });
        _tenantAccessor.TenantId.Returns("tenant-b");
        await lookup.FindWorkflowAsync("bookmark");

        await decorated.Received(2).FindWorkflowAsync("bookmark");
    }

    [Fact]
    public async Task SharedWorkflowLookup_EvictedDuringLookup_DoesNotCacheStaleResult()
    {
        var workflow = new Workflow
        {
            Identity = new("definition", 1, "version", Tenant.AgnosticTenantId)
        };
        var graph = new WorkflowGraph(workflow, new ActivityNode(workflow, string.Empty), []);
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decorated = Substitute.For<IHttpWorkflowLookupService>();
#pragma warning disable CS8620 // NSubstitute's Returns overload drops the interface's nullable result annotation for async callbacks.
        decorated.FindWorkflowAsync("bookmark").Returns(_ => LookupAsync());
#pragma warning restore CS8620
        var lookup = new CachingHttpWorkflowLookupService(decorated, _manager, _tenantAccessor);
        _tenantAccessor.Tenant.Returns(Tenant.Default);
        _tenantAccessor.TenantId.Returns(Tenant.DefaultTenantId);

        var pendingLookup = lookup.FindWorkflowAsync("bookmark");
        await lookupStarted.Task;
        await _manager.EvictWorkflowAsync("definition");
        releaseLookup.SetResult();
        await pendingLookup;
        await lookup.FindWorkflowAsync("bookmark");

        await decorated.Received(2).FindWorkflowAsync("bookmark");

        async Task<HttpWorkflowLookupResult> LookupAsync()
        {
            lookupStarted.TrySetResult();
            await releaseLookup.Task;
            return new(graph, []);
        }
    }

    [Fact]
    public async Task OriginalConstructor_PreservesUnscopedInvalidation()
    {
        var manager = new HttpWorkflowsCacheManager(_cache, Substitute.For<IHasher>());
        var token = _cache.GetToken(manager.GetWorkflowChangeTokenKey("definition"));

        await manager.EvictWorkflowAsync("definition");

        Assert.True(token.HasChanged);
    }
}
