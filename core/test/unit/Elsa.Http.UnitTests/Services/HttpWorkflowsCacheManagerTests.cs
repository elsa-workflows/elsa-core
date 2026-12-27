using Elsa.Caching.Options;
using Elsa.Caching.Services;
using Elsa.Common.Multitenancy;
using Elsa.Http.Services;
using Elsa.Workflows;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;

namespace Elsa.Http.UnitTests.Services;

public class HttpWorkflowsCacheManagerTests
{
    [Fact]
    public async Task Evictions_OnlyInvalidateTokensForTheCurrentTenant()
    {
        var cache = new CacheManager(
            new MemoryCache(new MemoryCacheOptions()),
            new ChangeTokenSignaler(new ChangeTokenSignalInvoker()),
            Microsoft.Extensions.Options.Options.Create(new CachingOptions()));
        var tenantAccessor = Substitute.For<ITenantAccessor>();
        var manager = new HttpWorkflowsCacheManager(cache, Substitute.For<IHasher>(), tenantAccessor);

        tenantAccessor.TenantId.Returns("tenant-a");
        var tenantAWorkflowToken = cache.GetToken(manager.GetWorkflowChangeTokenKey("definition"));
        var tenantATriggerToken = cache.GetToken(manager.GetTriggerChangeTokenKey("bookmark"));

        tenantAccessor.TenantId.Returns("tenant-b");
        var tenantBWorkflowToken = cache.GetToken(manager.GetWorkflowChangeTokenKey("definition"));
        var tenantBTriggerToken = cache.GetToken(manager.GetTriggerChangeTokenKey("bookmark"));

        tenantAccessor.TenantId.Returns("tenant-a");
        await manager.EvictWorkflowAsync("definition");
        await manager.EvictTriggerAsync("bookmark");

        Assert.True(tenantAWorkflowToken.HasChanged);
        Assert.True(tenantATriggerToken.HasChanged);
        Assert.False(tenantBWorkflowToken.HasChanged);
        Assert.False(tenantBTriggerToken.HasChanged);
    }
}
