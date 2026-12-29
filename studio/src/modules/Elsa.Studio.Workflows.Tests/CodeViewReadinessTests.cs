using System.Reflection;
using Bunit;
using Elsa.Api.Client.Resources.WorkflowDefinitions.Models;
using Elsa.Studio.Components;
using Elsa.Studio.Contracts;
using Elsa.Studio.Localization;
using Elsa.Studio.Testing;
using Elsa.Studio.Workflows.Components.WorkflowDefinitionEditor.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop.Infrastructure;
using MudBlazor;
using MudBlazor.Services;
using Xunit;

namespace Elsa.Studio.Workflows.Tests;

public sealed class CodeViewReadinessTests : BunitContext, IAsyncLifetime
{
    private CodeViewHost? _host;

    public CodeViewReadinessTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLogging();
        Services.AddSingleton<ILocalizer, TestLocalizer>();
        Services.AddSingleton<IUserMessageService, SilentUserMessageService>();
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public void Apply_WhileWaitForMonacoIsPending_DoesNotReadTheEditor()
    {
        // bUnit Render waits for OnAfterRenderAsync, so the waitForMonaco handler is the
        // window where the JS editor does not exist yet.
        var module = JSInterop.SetupModule(StudioCodeEditor.MonacoReadyModulePath);
        var applied = false;
        var inspected = false;

        module.AddInvocationHandler(new WaitForMonacoThenInspectHandler(() =>
        {
            Assert.NotNull(_host?.View);
            var codeView = GetRendered(_host.View);
            Assert.False(codeView.FindComponent<StudioCodeEditor>().Instance.IsReady);

            var apply = FindApplyButton(codeView);
            Assert.True(apply.Instance.Disabled);
            Assert.True(FindAutoApplySwitch(codeView).Instance.Disabled);

            apply.Instance.OnClick.InvokeAsync();
            inspected = true;
        }));

        Render<MudPopoverProvider>();
        var cut = Render<CodeViewHost>(parameters => parameters
            .Add(x => x.Json, """{"id":"wf"}""")
            .Add(x => x.Apply, _ =>
            {
                applied = true;
                return Task.CompletedTask;
            })
            .Add(x => x.Captured, host => _host = host));

        Assert.True(inspected);
        Assert.False(applied);
        Assert.Equal(0, CountInvocations("getValue"));
        Assert.True(cut.FindComponent<StudioCodeEditor>().Instance.IsReady);
        Assert.False(FindApplyButton(cut.FindComponent<CodeView>()).Instance.Disabled);
        Assert.False(FindAutoApplySwitch(cut.FindComponent<CodeView>()).Instance.Disabled);
    }

    private IRenderedComponent<CodeView> GetRendered(CodeView instance)
    {
        var renderer = Renderer;
        for (var type = renderer.GetType(); type is not null; type = type.BaseType)
        {
            var method = type.GetMethod(
                "GetComponentState",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                [typeof(IComponent)]);
            if (method is not null)
                return (IRenderedComponent<CodeView>)method.Invoke(renderer, [instance])!;
        }

        throw new InvalidOperationException("GetComponentState was not found on the bUnit renderer.");
    }

    private static IRenderedComponent<MudIconButton> FindApplyButton(IRenderedComponent<CodeView> codeView) =>
        codeView.FindComponents<MudIconButton>()
            .Single(button => button.Instance.Class?.Contains("code-view-apply", StringComparison.Ordinal) == true);

    private static IRenderedComponent<MudSwitch<bool>> FindAutoApplySwitch(IRenderedComponent<CodeView> codeView) =>
        codeView.FindComponents<MudSwitch<bool>>()
            .Single(button => button.Instance.Class?.Contains("code-view-auto-apply", StringComparison.Ordinal) == true);

    private int CountInvocations(string identifier) =>
        JSInterop.Invocations.Count(invocation =>
            invocation.Identifier.Contains(identifier, StringComparison.OrdinalIgnoreCase));

    private sealed class CodeViewHost : ComponentBase
    {
        public CodeView? View { get; private set; }

        [Parameter] public string Json { get; set; } = string.Empty;
        [Parameter] public Func<WorkflowDefinition, Task>? Apply { get; set; }
        [Parameter] public Action<CodeViewHost>? Captured { get; set; }

        protected override void OnInitialized() => Captured?.Invoke(this);

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<CodeView>(0);
            builder.AddAttribute(1, nameof(CodeView.WorkflowDefinitionSerialized), Json);
            builder.AddAttribute(2, nameof(CodeView.ApplyWorkflowDefinition), Apply);
            builder.AddComponentReferenceCapture(3, value => View = (CodeView)value);
            builder.CloseComponent();
        }
    }

    private sealed class WaitForMonacoThenInspectHandler : JSRuntimeInvocationHandler
    {
        private readonly Action _onWaiting;

        public WaitForMonacoThenInspectHandler(Action onWaiting)
            : base(invocation => string.Equals(invocation.Identifier, "waitForMonaco", StringComparison.Ordinal), isCatchAllHandler: false)
        {
            _onWaiting = onWaiting;
        }

        protected override async Task<IJSVoidResult> HandleAsync(JSRuntimeInvocation invocation)
        {
            var task = base.HandleAsync(invocation);
            _onWaiting();
            SetVoidResult();
            return await task;
        }
    }

    private sealed class SilentUserMessageService : IUserMessageService
    {
        public void ShowSnackbarTextMessage(string message, Severity severity = Severity.Normal, Action<SnackbarOptions>? snackbarOptions = null)
        {
        }

        public void ShowSnackbarTextMessage(IEnumerable<string> messages, Severity severity = Severity.Normal, Action<SnackbarOptions>? snackbarOptions = null)
        {
        }
    }
}
