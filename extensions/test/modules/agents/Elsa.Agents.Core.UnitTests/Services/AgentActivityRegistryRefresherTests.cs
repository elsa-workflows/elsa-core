using Elsa.Agents;
using Elsa.Agents.Activities;
using Elsa.Agents.Activities.ActivityProviders;
using Elsa.Agents.Activities.Handlers;
using Elsa.Agents.Activities.Services;
using Elsa.Agents.Persistence;
using Elsa.Agents.Persistence.Contracts;
using Elsa.Agents.Persistence.Entities;
using Elsa.Agents.Persistence.Notifications;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Expressions.Contracts;
using Elsa.Tenants.Options;
using Elsa.Workflows;
using Elsa.Workflows.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Elsa.Agents.Core.UnitTests.Services;

public class AgentActivityRegistryRefresherTests
{
    [Fact]
    public async Task RefreshAsync_ClearsProviderDescriptors_WhenAgentStoreIsEmpty()
    {
        var registry = Substitute.For<IActivityRegistry>();
        var refresher = CreateRefresher(registry, new KernelConfig());

        await refresher.RefreshAsync();

        registry.Received(1).ClearProvider(typeof(AgentActivityProvider));
        await registry.DidNotReceive().RefreshDescriptorsAsync(Arg.Any<IActivityProvider>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RefreshAsync_RefreshesDescriptors_WhenAgentStoreHasAgents()
    {
        var registry = Substitute.For<IActivityRegistry>();
        var describer = Substitute.For<IActivityDescriber>();
        describer.DescribeActivityAsync(typeof(AgentActivity), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new ActivityDescriptor
            {
                Name = nameof(AgentActivity),
                TypeName = typeof(AgentActivity).FullName!,
                Namespace = typeof(AgentActivity).Namespace!,
                ClrType = typeof(AgentActivity)
            }));

        var kernelConfig = new KernelConfig();
        kernelConfig.Agents["triage"] = new AgentConfig
        {
            Name = "triage",
            FunctionName = "triage",
            OutputVariable = new OutputVariableConfig { Type = "string", Description = "Agent output" }
        };

        var provider = new AgentActivityProvider(CreateKernelConfigProvider(kernelConfig), describer, Substitute.For<IWellKnownTypeRegistry>());
        var refresher = CreateRefresher(registry, provider);

        await refresher.RefreshAsync();

        await registry.Received(1).RefreshDescriptorsAsync(provider, Arg.Any<CancellationToken>());
        registry.DidNotReceive().ClearProvider(typeof(AgentActivityProvider));
    }

    [Fact]
    public async Task RefreshAsync_CoalescesConcurrentRequestsToOneRunningAndOnePendingRefresh()
    {
        var registry = Substitute.For<IActivityRegistry>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        var kernelConfigProvider = Substitute.For<IKernelConfigProvider>();
        kernelConfigProvider.GetKernelConfigAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.TrySetResult();
                await gate.Task;
            }

            return new KernelConfig();
        });

        var provider = new AgentActivityProvider(kernelConfigProvider, Substitute.For<IActivityDescriber>(), Substitute.For<IWellKnownTypeRegistry>());
        var refresher = CreateRefresher(registry, provider);

        var first = refresher.RefreshAsync();
        await entered.Task;
        var others = Enumerable.Range(0, 4).Select(_ => refresher.RefreshAsync()).ToArray();

        gate.SetResult();
        await Task.WhenAll([first, .. others]);

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RefreshAsync_DoesNotWaitForARefreshRunningInAnotherTenant()
    {
        var registry = Substitute.For<IActivityRegistry>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var tenantId = "tenant-a";

        var kernelConfigProvider = Substitute.For<IKernelConfigProvider>();
        kernelConfigProvider.GetKernelConfigAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.TrySetResult();
                await release.Task;
            }

            return new KernelConfig();
        });

        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns(_ => tenantId);

        var provider = new AgentActivityProvider(kernelConfigProvider, Substitute.For<IActivityDescriber>(), Substitute.For<IWellKnownTypeRegistry>());
        var refresher = CreateRefresher(registry, provider, tenantAccessor);

        var first = refresher.RefreshAsync();
        await entered.Task;

        tenantId = "tenant-b";
        await refresher.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, calls);
        release.SetResult();
        await first;
    }

    [Fact]
    public async Task RefreshAsync_RetriesPendingRefresh_WhenFollowUpRefreshFails()
    {
        var registry = Substitute.For<IActivityRegistry>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        var kernelConfigProvider = Substitute.For<IKernelConfigProvider>();
        kernelConfigProvider.GetKernelConfigAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                entered.TrySetResult();
                await gate.Task;
                return new KernelConfig();
            }

            if (call == 2)
                throw new InvalidOperationException("Agent store unavailable.");

            return new KernelConfig();
        });

        var provider = new AgentActivityProvider(kernelConfigProvider, Substitute.For<IActivityDescriber>(), Substitute.For<IWellKnownTypeRegistry>());
        var refresher = CreateRefresher(registry, provider);

        var first = refresher.RefreshAsync();
        await entered.Task;
        var second = refresher.RefreshAsync();

        gate.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        await second;

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task RefreshActivityRegistry_ResolvedFromDI_UsesRefresher()
    {
        var registry = Substitute.For<IActivityRegistry>();
        var provider = new AgentActivityProvider(CreateKernelConfigProvider(new KernelConfig()), Substitute.For<IActivityDescriber>(), Substitute.For<IWellKnownTypeRegistry>());
        var services = new ServiceCollection();
        services.AddScoped(_ => provider);
        services.AddSingleton(registry);
        services.AddSingleton(Substitute.For<ITenantAccessor>());
        services.AddSingleton<AgentActivityRegistryRefresher>();
        services.AddScoped<RefreshActivityRegistry>();
        await using var serviceProvider = services.BuildServiceProvider();
        using var scope = serviceProvider.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<RefreshActivityRegistry>();

        await handler.HandleAsync(new AgentDefinitionsChanged(), CancellationToken.None);

        registry.Received(1).ClearProvider(typeof(AgentActivityProvider));
    }

    [Fact]
    public async Task RefreshActivityRegistry_TwoArgumentConstructor_RefreshesDescriptors()
    {
        var registry = Substitute.For<IActivityRegistry>();
        var provider = new AgentActivityProvider(CreateKernelConfigProvider(new KernelConfig()), Substitute.For<IActivityDescriber>(), Substitute.For<IWellKnownTypeRegistry>());
#pragma warning disable CS0618
        var handler = new RefreshActivityRegistry(registry, provider);
#pragma warning restore CS0618

        await handler.HandleAsync(new AgentDefinitionsChanged(), CancellationToken.None);

        await registry.Received(1).RefreshDescriptorsAsync(provider, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RefreshAsync_DoesNotRemoveAnotherTenantsAgentDescriptors_WhenCurrentTenantStoreIsEmpty()
    {
        var tenantId = "tenant-a";
        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns(_ => tenantId);

        var kernelConfigProvider = Substitute.For<IKernelConfigProvider>();
        kernelConfigProvider.GetKernelConfigAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            var kernelConfig = new KernelConfig();
            if (tenantId == "tenant-a")
                kernelConfig.Agents["triage"] = CreateAgentConfig();

            return Task.FromResult(kernelConfig);
        });

        var describer = CreateDescriber();
        var provider = new AgentActivityProvider(
            kernelConfigProvider,
            describer,
            Substitute.For<IWellKnownTypeRegistry>(),
            Substitute.For<ITenantScopedAgentStore>(),
            tenantAccessor,
            Options.Create(new TenantsOptions { IsEnabled = true }));
        var registry = new ActivityRegistry(describer, [], tenantAccessor, NullLogger<ActivityRegistry>.Instance);
        var refresher = CreateRefresher(registry, provider, tenantAccessor);

        await refresher.RefreshAsync();
        const string typeName = "Elsa.Agents.AgentActivity.Triage";
        Assert.NotNull(registry.Find(typeName));

        tenantId = "tenant-b";
        await refresher.RefreshAsync();

        tenantId = "tenant-a";
        Assert.NotNull(registry.Find(typeName));
    }

    [Fact]
    public async Task RefreshActivityRegistry_SharedMemoryAgentStore_RemovesDescriptorsForAllTenants_WhenLastAgentIsDeleted()
    {
        var tenantId = "tenant-a";
        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns(_ => tenantId);
        var describer = CreateDescriber();
        var registry = new ActivityRegistry(describer, [], tenantAccessor, NullLogger<ActivityRegistry>.Instance);

        var services = new ServiceCollection();
        services.AddSingleton(tenantAccessor);
        services.AddSingleton(describer);
        services.AddSingleton(Substitute.For<IWellKnownTypeRegistry>());
        services.AddSingleton<IActivityRegistry>(registry);
        services.AddSingleton<IOptions<TenantsOptions>>(Options.Create(new TenantsOptions { IsEnabled = true }));
        services.AddSingleton<MemoryStore<AgentDefinition>>();
        services.AddScoped<MemoryAgentStore>();
        services.AddScoped<IAgentStore>(sp => sp.GetRequiredService<MemoryAgentStore>());
        services.AddScoped<StoreKernelConfigProvider>();
        services.AddScoped<IKernelConfigProvider>(sp => sp.GetRequiredService<StoreKernelConfigProvider>());
        services.AddScoped<AgentActivityProvider>();
        services.AddSingleton<AgentActivityRegistryRefresher>();
        services.AddScoped<RefreshActivityRegistry>();
        await using var serviceProvider = services.BuildServiceProvider();

        var agent = new AgentDefinition
        {
            Id = "agent-1",
            Name = "triage",
            Description = "Triage agent",
            AgentConfig = CreateAgentConfig()
        };

        using (var scope = serviceProvider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IAgentStore>().AddAsync(agent);

        await using (var scope = serviceProvider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<RefreshActivityRegistry>().HandleAsync(new AgentDefinitionsChanged(), CancellationToken.None);

        const string typeName = "Elsa.Agents.AgentActivity.Triage";
        Assert.NotNull(registry.Find(typeName));
        Assert.Null(Assert.Single(registry.ListByProvider(typeof(AgentActivityProvider))).TenantId);

        // The shared in-memory store lists the same agents for every tenant, so the descriptors stay
        // tenant-agnostic and deleting the last agent in tenant B removes it for tenant A as well.
        tenantId = "tenant-b";
        using (var scope = serviceProvider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IAgentStore>().DeleteAsync(agent);

        await using (var scope = serviceProvider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<RefreshActivityRegistry>().HandleAsync(new AgentDefinitionsChanged(), CancellationToken.None);

        tenantId = "tenant-a";
        Assert.Null(registry.Find(typeName));
    }

    [Fact]
    public async Task GetDescriptorsAsync_StampsDescriptorsWithCurrentTenant_WhenTenantScopedStoreAndTenantFilteringIsEnabled()
    {
        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns("tenant-a");
        var kernelConfig = new KernelConfig();
        kernelConfig.Agents["triage"] = CreateAgentConfig();
        var provider = new AgentActivityProvider(
            CreateKernelConfigProvider(kernelConfig),
            CreateDescriber(),
            Substitute.For<IWellKnownTypeRegistry>(),
            Substitute.For<ITenantScopedAgentStore>(),
            tenantAccessor,
            Options.Create(new TenantsOptions { IsEnabled = true }));

        var descriptor = Assert.Single(await provider.GetDescriptorsAsync());

        Assert.Equal("tenant-a", descriptor.TenantId);
    }

    [Fact]
    public async Task GetDescriptorsAsync_LeavesDescriptorsTenantAgnostic_WhenTenantFilteringIsDisabled()
    {
        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns("tenant-a");
        var kernelConfig = new KernelConfig();
        kernelConfig.Agents["triage"] = CreateAgentConfig();
        var provider = new AgentActivityProvider(
            CreateKernelConfigProvider(kernelConfig),
            CreateDescriber(),
            Substitute.For<IWellKnownTypeRegistry>(),
            Substitute.For<ITenantScopedAgentStore>(),
            tenantAccessor,
            Options.Create(new TenantsOptions()));

        var descriptor = Assert.Single(await provider.GetDescriptorsAsync());

        Assert.Null(descriptor.TenantId);
    }

    [Fact]
    public async Task RefreshAsync_RemovesAgentDescriptors_WhenDefaultTenantStoreIsEmpty()
    {
        var hasAgents = true;
        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns(Tenant.DefaultTenantId);

        var kernelConfigProvider = Substitute.For<IKernelConfigProvider>();
        kernelConfigProvider.GetKernelConfigAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            var kernelConfig = new KernelConfig();
            if (hasAgents)
                kernelConfig.Agents["triage"] = CreateAgentConfig();

            return Task.FromResult(kernelConfig);
        });

        var describer = CreateDescriber();
        var provider = new AgentActivityProvider(
            kernelConfigProvider,
            describer,
            Substitute.For<IWellKnownTypeRegistry>(),
            Substitute.For<ITenantScopedAgentStore>(),
            tenantAccessor,
            Options.Create(new TenantsOptions { IsEnabled = true }));
        var registry = new ActivityRegistry(describer, [], tenantAccessor, NullLogger<ActivityRegistry>.Instance);
        var refresher = CreateRefresher(registry, provider, tenantAccessor);

        await refresher.RefreshAsync();
        const string typeName = "Elsa.Agents.AgentActivity.Triage";
        Assert.NotNull(registry.Find(typeName));

        hasAgents = false;
        await refresher.RefreshAsync();

        Assert.Null(registry.Find(typeName));
    }

    private static AgentConfig CreateAgentConfig() => new()
    {
        Name = "triage",
        FunctionName = "triage",
        OutputVariable = new OutputVariableConfig { Type = "string" }
    };

    private static IActivityDescriber CreateDescriber()
    {
        var describer = Substitute.For<IActivityDescriber>();
        describer.DescribeActivityAsync(typeof(AgentActivity), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new ActivityDescriptor
            {
                Name = nameof(AgentActivity),
                TypeName = typeof(AgentActivity).FullName!,
                Namespace = typeof(AgentActivity).Namespace!,
                ClrType = typeof(AgentActivity)
            }));
        return describer;
    }

    private static AgentActivityRegistryRefresher CreateRefresher(IActivityRegistry registry, KernelConfig kernelConfig)
    {
        var provider = new AgentActivityProvider(CreateKernelConfigProvider(kernelConfig), Substitute.For<IActivityDescriber>(), Substitute.For<IWellKnownTypeRegistry>());
        return CreateRefresher(registry, provider);
    }

    private static AgentActivityRegistryRefresher CreateRefresher(IActivityRegistry registry, AgentActivityProvider provider, ITenantAccessor? tenantAccessor = null)
    {
        tenantAccessor ??= Substitute.For<ITenantAccessor>();
        var serviceProvider = new ServiceCollection().AddScoped(_ => provider).BuildServiceProvider();
        return new AgentActivityRegistryRefresher(serviceProvider.GetRequiredService<IServiceScopeFactory>(), registry, tenantAccessor);
    }

    private static IKernelConfigProvider CreateKernelConfigProvider(KernelConfig kernelConfig)
    {
        var provider = Substitute.For<IKernelConfigProvider>();
        provider.GetKernelConfigAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(kernelConfig));
        return provider;
    }
}
