using BlazorMonaco.Editor;
using Bunit;
using Elsa.Api.Client.Resources.WorkflowDefinitions.Models;
using Elsa.Studio.Components;
using Elsa.Studio.Contracts;
using Elsa.Studio.Localization;
using Elsa.Studio.Testing;
using Elsa.Studio.Workflows.Components.WorkflowDefinitionEditor.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Xunit;

namespace Elsa.Studio.Workflows.Tests;

public sealed class CodeViewAutoApplyTests : BunitContext, IAsyncLifetime
{
    private const string SeedJson = """{"Name":"seed","DefinitionId":"d1"}""";
    private const string PropsJson = """{"Name":"from-props","DefinitionId":"d1"}""";
    private const string UserJson = """{"Name":"from-user","DefinitionId":"d1"}""";
    private string _monacoValue = SeedJson;
    private readonly RecordingUserMessageService _messages = new();

    public CodeViewAutoApplyTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule(StudioCodeEditor.MonacoReadyModulePath);
        JSInterop.Setup<TextModel>("blazorMonaco.editor.getInstanceModel", _ => true)
            .SetResult(new TextModel { Uri = "inmemory://model/1" });
        JSInterop.AddInvocationHandler(new CurrentValueHandler(() => _monacoValue));
        Services.AddMudServices();
        Services.AddLogging();
        Services.AddSingleton<ILocalizer, TestLocalizer>();
        Services.AddSingleton<IUserMessageService>(_messages);
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public async Task DelayedContentChangedAfterPropertiesUpdate_DoesNotApplyOrWarn_AndLaterUserEditAutoApplies()
    {
        var applied = new List<string>();
        var cut = RenderCodeView(json =>
        {
            applied.Add(json.Name ?? string.Empty);
            return Task.CompletedTask;
        });

        await cut.InvokeAsync(() => cut.Instance.UpdateCodeViewFromEditorAsync(PropsJson));
        _monacoValue = PropsJson;
        await RaiseContentChangedAsync(cut);

        Assert.Empty(applied);
        Assert.DoesNotContain("No changes to apply", _messages.Messages);

        _monacoValue = UserJson;
        await RaiseContentChangedAndWaitForDebounceAsync(cut);

        Assert.Equal(["from-user"], applied);
        Assert.DoesNotContain("No changes to apply", _messages.Messages);
    }

    [Fact]
    public async Task DelayedContentChangedAfterReload_DoesNotApplyOrWarn_AndLaterUserEditAutoApplies()
    {
        var applied = new List<string>();
        var cut = RenderCodeView(json =>
        {
            applied.Add(json.Name ?? string.Empty);
            return Task.CompletedTask;
        });

        _monacoValue = "NOTJSON";
        await cut.Find("button.code-view-apply").ClickAsync();
        Assert.Contains("invalid", cut.Markup, StringComparison.OrdinalIgnoreCase);

        await cut.Find("button.code-view-reload").ClickAsync();
        _monacoValue = SeedJson;
        await RaiseContentChangedAsync(cut);

        Assert.Empty(applied);
        Assert.DoesNotContain("No changes to apply", _messages.Messages);

        _monacoValue = UserJson;
        await RaiseContentChangedAndWaitForDebounceAsync(cut);

        Assert.Equal(["from-user"], applied);
        Assert.DoesNotContain("No changes to apply", _messages.Messages);
    }

    [Fact]
    public async Task ApplyWithNoChanges_ShowsNoChangesToApply()
    {
        var cut = RenderCodeView(_ => Task.CompletedTask);

        await cut.Find("button.code-view-apply").ClickAsync();

        Assert.Contains("No changes to apply", _messages.Messages);
    }

    private IRenderedComponent<CodeView> RenderCodeView(Func<WorkflowDefinition, Task> apply)
    {
        Render<MudPopoverProvider>();
        return Render<CodeView>(parameters => parameters
            .Add(x => x.WorkflowDefinitionSerialized, SeedJson)
            .Add(x => x.AutoApply, true)
            .Add(x => x.ApplyWorkflowDefinition, apply));
    }

    private static Task RaiseContentChangedAsync(IRenderedComponent<CodeView> cut) =>
        cut.InvokeAsync(() => cut.FindComponent<StudioCodeEditor>().Instance.OnDidChangeModelContent.InvokeAsync(new ModelContentChangedEvent()));

    /// <summary>
    /// The trailing debounce runs on a timer thread and marshals back with <c>InvokeAsync</c>.
    /// bUnit does not pump that queue until the test thread re-enters the renderer.
    /// </summary>
    private static async Task RaiseContentChangedAndWaitForDebounceAsync(IRenderedComponent<CodeView> cut)
    {
        await RaiseContentChangedAsync(cut);
        await Task.Delay(750);
        await cut.InvokeAsync(() => { });
    }

    private sealed class CurrentValueHandler : JSRuntimeInvocationHandler<string>
    {
        private readonly Func<string> _value;

        public CurrentValueHandler(Func<string> value)
            : base(invocation => invocation.Identifier.Contains("getValue", StringComparison.OrdinalIgnoreCase), isCatchAllHandler: false)
        {
            _value = value;
        }

        protected override Task<string> HandleAsync(JSRuntimeInvocation invocation)
        {
            SetResult(_value());
            return base.HandleAsync(invocation);
        }
    }

    private sealed class RecordingUserMessageService : IUserMessageService
    {
        public List<string> Messages { get; } = [];

        public void ShowSnackbarTextMessage(string message, Severity severity = Severity.Normal, Action<SnackbarOptions>? snackbarOptions = null) =>
            Messages.Add(message);

        public void ShowSnackbarTextMessage(IEnumerable<string> messages, Severity severity = Severity.Normal, Action<SnackbarOptions>? snackbarOptions = null) =>
            Messages.AddRange(messages);
    }
}
