using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using OptionsFactory = Microsoft.Extensions.Options.Options;

namespace Elsa.Agents.Core.UnitTests.Services;

public class AgentExecutionSettingsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvokeAsync_PassesExecutionSettingsToChatService(bool useInvoker)
    {
        var chat = new RecordingChatService();
        var config = new AgentConfig
        {
            Name = "TestAgent",
            Description = "Test",
            PromptTemplate = "Return a JSON object.",
            ExecutionSettings = new()
            {
                Temperature = 0.25,
                TopP = 0.5,
                MaxTokens = 123,
                PresencePenalty = 0.75,
                FrequencyPenalty = 1.25,
                ResponseFormat = "json_object"
            }
        };
        var options = OptionsFactory.Create(new AgentsOptions
        {
            Agents = [config],
            ServiceDescriptors =
            [
                new() { Name = "TestChat", ConfigureKernel = builder => builder.Services.AddSingleton<IChatCompletionService>(chat) }
            ]
        });
        using var services = new ServiceCollection().BuildServiceProvider();
        var factory = new AgentFactory(new EmptySkillDiscoverer(), services, options, NullLogger<AgentFactory>.Instance);

        if (useInvoker)
        {
            var invoker = new AgentInvoker(new KernelConfigProvider(options), factory);
            await invoker.InvokeAsync(new InvokeAgentRequest { AgentName = config.Name });
        }
        else
        {
            var agent = factory.CreateAgent(config);
            var history = new ChatHistory();
            history.AddUserMessage("Hello");
            await agent.InvokeAsync(history).LastAsync();
        }

        var settings = Assert.IsType<OpenAIPromptExecutionSettings>(chat.Settings);
        Assert.Equal(0.25, settings.Temperature);
        Assert.Equal(0.5, settings.TopP);
        Assert.Equal(123, settings.MaxTokens);
        Assert.Equal(0.75, settings.PresencePenalty);
        Assert.Equal(1.25, settings.FrequencyPenalty);
        Assert.Equal("json_object", settings.ResponseFormat);
        Assert.IsType<AutoFunctionChoiceBehavior>(settings.FunctionChoiceBehavior);
        Assert.NotEqual(config.PromptTemplate, settings.ChatSystemPrompt);
        Assert.NotNull(chat.Kernel);
    }

    private sealed class EmptySkillDiscoverer : ISkillDiscoverer
    {
        public IEnumerable<SkillDescriptor> DiscoverSkills() => [];
    }

    private sealed class RecordingChatService : IChatCompletionService
    {
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public PromptExecutionSettings? Settings { get; private set; }
        public Kernel? Kernel { get; private set; }

        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            Settings = executionSettings;
            Kernel = kernel;
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant, "{}")]);
        }

        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}