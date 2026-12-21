using Elsa.Agents;
using Elsa.Agents.Activities;
using Elsa.Agents.Activities.ActivityProviders;
using Elsa.Agents.Activities.Services;
using Elsa.Expressions.Contracts;
using Elsa.Workflows;
using Elsa.Workflows.Models;
using Microsoft.Extensions.DependencyInjection;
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
        var serviceProvider = new ServiceCollection().AddScoped(_ => provider).BuildServiceProvider();
        var refresher = new AgentActivityRegistryRefresher(serviceProvider.GetRequiredService<IServiceScopeFactory>(), registry);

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
        var serviceProvider = new ServiceCollection().AddScoped(_ => provider).BuildServiceProvider();
        var refresher = new AgentActivityRegistryRefresher(serviceProvider.GetRequiredService<IServiceScopeFactory>(), registry);

        var first = refresher.RefreshAsync();
        await entered.Task;
        var others = Enumerable.Range(0, 4).Select(_ => refresher.RefreshAsync()).ToArray();

        gate.SetResult();
        await Task.WhenAll([first, .. others]);

        Assert.Equal(2, calls);
    }

    private static AgentActivityRegistryRefresher CreateRefresher(IActivityRegistry registry, KernelConfig kernelConfig)
    {
        var provider = new AgentActivityProvider(CreateKernelConfigProvider(kernelConfig), Substitute.For<IActivityDescriber>(), Substitute.For<IWellKnownTypeRegistry>());
        var serviceProvider = new ServiceCollection().AddScoped(_ => provider).BuildServiceProvider();
        return new AgentActivityRegistryRefresher(serviceProvider.GetRequiredService<IServiceScopeFactory>(), registry);
    }

    private static IKernelConfigProvider CreateKernelConfigProvider(KernelConfig kernelConfig)
    {
        var provider = Substitute.For<IKernelConfigProvider>();
        provider.GetKernelConfigAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(kernelConfig));
        return provider;
    }
}
