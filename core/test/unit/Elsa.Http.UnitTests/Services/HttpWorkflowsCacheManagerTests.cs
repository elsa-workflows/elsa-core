using Elsa.Caching;
using Elsa.Caching.Options;
using Elsa.Caching.Services;
using Elsa.Common.Multitenancy;
using Elsa.Http.Services;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Models;
using Microsoft.Extensions.Caching.Memory;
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
        _manager = new(_cache, Substitute.For<IHasher>(), _tenantAccessor, _tenantsProvider);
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
        _tenantAccessor.TenantId.Returns("tenant-a");
        _tenantAccessor.Tenant.Returns(new Tenant { Id = "tenant-a" });

        await lookup.FindWorkflowAsync("bookmark");
        await _manager.EvictWorkflowAsync("definition");
        await lookup.FindWorkflowAsync("bookmark");

        await decorated.Received(2).FindWorkflowAsync("bookmark");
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
