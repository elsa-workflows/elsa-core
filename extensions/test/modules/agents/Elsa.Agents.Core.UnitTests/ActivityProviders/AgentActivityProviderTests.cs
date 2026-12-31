using System.Text.Json;
using Elsa.Agents.Activities;
using Elsa.Agents.Activities.ActivityProviders;
using Elsa.Expressions.Contracts;
using Elsa.Workflows;
using Elsa.Workflows.Models;
using NSubstitute;

namespace Elsa.Agents.Core.UnitTests.ActivityProviders;

public class AgentActivityProviderTests
{
    [Fact]
    public async Task GetDescriptorsAsync_DefaultsDescriptorRunAsynchronouslyToTrue()
    {
        var descriptor = await CreateDescriptorAsync();

        Assert.True(descriptor.RunAsynchronously);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Constructor_HonorsRunAsynchronouslyFromActivityJson(bool runAsynchronously)
    {
        var json = $$"""{"id":"agent-1","nodeId":"Node1","type":"Elsa.Agents.AgentActivity.AskAssistant","runAsynchronously":{{runAsynchronously.ToString().ToLowerInvariant()}}}""";

        var activity = await ConstructActivityAsync(json);

        Assert.Equal(runAsynchronously, activity.RunAsynchronously);
    }

    [Fact]
    public async Task Constructor_WhenRunAsynchronouslyIsOmitted_UsesDescriptorDefault()
    {
        var activity = await ConstructActivityAsync("""{"id":"agent-1","nodeId":"Node1","type":"Elsa.Agents.AgentActivity.AskAssistant"}""");

        Assert.True(activity.RunAsynchronously);
    }

    private static async Task<AgentActivity> ConstructActivityAsync(string json)
    {
        var descriptor = await CreateDescriptorAsync();
        var context = JsonActivityConstructorContextHelper.Create(descriptor, JsonDocument.Parse(json).RootElement, new JsonSerializerOptions());
        var result = descriptor.Constructor(context);

        return Assert.IsType<AgentActivity>(result.Activity);
    }

    private static async Task<ActivityDescriptor> CreateDescriptorAsync()
    {
        var kernelConfigProvider = Substitute.For<IKernelConfigProvider>();
        var kernelConfig = new KernelConfig();
        kernelConfig.Agents["assistant"] = new AgentConfig
        {
            Name = "assistant",
            FunctionName = "AskAssistant",
            Description = "Answers questions",
            PromptTemplate = "You are a helpful assistant.",
            OutputVariable = new OutputVariableConfig
            {
                Description = "The answer",
                Type = "String"
            }
        };
        kernelConfigProvider.GetKernelConfigAsync(Arg.Any<CancellationToken>()).Returns(kernelConfig);

        var activityDescriber = Substitute.For<IActivityDescriber>();
        activityDescriber.DescribeActivityAsync(typeof(AgentActivity), Arg.Any<CancellationToken>())
            .Returns(new ActivityDescriptor
            {
                Name = "AgentActivity",
                TypeName = "Elsa.Agents.Activities.AgentActivity",
                ClrType = typeof(AgentActivity)
            });

        var wellKnownTypeRegistry = Substitute.For<IWellKnownTypeRegistry>();
        var provider = new AgentActivityProvider(kernelConfigProvider, activityDescriber, wellKnownTypeRegistry);
        var descriptors = await provider.GetDescriptorsAsync();

        return Assert.Single(descriptors);
    }
}
