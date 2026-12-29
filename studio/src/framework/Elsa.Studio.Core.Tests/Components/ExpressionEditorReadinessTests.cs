using BlazorMonaco.Editor;
using Bunit;
using Elsa.Api.Client.Resources.Scripting.Models;
using Elsa.Studio.Components;
using Elsa.Studio.Contracts;
using Elsa.Studio.Localization;
using Elsa.Studio.Services;
using Elsa.Studio.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop.Infrastructure;
using MudBlazor;
using MudBlazor.Services;
using Xunit;

namespace Elsa.Studio.Core.Tests.Components;

public sealed class ExpressionEditorReadinessTests : BunitContext, IAsyncLifetime
{
    private ExpressionEditorHost? _host;

    public ExpressionEditorReadinessTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<TextModel>("blazorMonaco.editor.getInstanceModel", _ => true)
            .SetResult(new TextModel { Uri = "inmemory://model/1" });
        Services.AddMudServices();
        Services.AddLogging();
        Services.AddSingleton<ILocalizer, TestLocalizer>();
        Services.AddSingleton<IExpressionService>(new StubExpressionService());
        Services.AddSingleton<IUIHintService, StubUiHintService>();
        Services.AddSingleton(new TypeDefinitionService(new UnusedBackend()));
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public async Task SyntaxSelected_WhileWaitForMonacoIsPending_IsKeptWhenUpdateAsyncResumes()
    {
        var module = JSInterop.SetupModule(StudioCodeEditor.MonacoReadyModulePath);
        Task? pendingUpdate = null;

        module.AddInvocationHandler(new WaitForMonacoThenInspectHandler(async () =>
        {
            var editor = _host?.Editor;
            Assert.NotNull(editor);

            pendingUpdate = editor.UpdateAsync(new Expression("JavaScript", "old"));
            await editor.OnSyntaxSelectedAsync("Liquid");
        }));

        Render<MudPopoverProvider>();
        var cut = Render<ExpressionEditorHost>(parameters => parameters
            .Add(x => x.Expression, new Expression("JavaScript", "old"))
            .Add(x => x.Captured, host => _host = host));

        Assert.NotNull(pendingUpdate);
        await pendingUpdate;

        Assert.Equal("Liquid", _host?.LastChanged?.Type);
        Assert.Equal("Liquid", cut.FindComponent<MudMenu>().Instance.Label);
        Assert.True(cut.FindComponent<StudioCodeEditor>().Instance.IsReady);
    }

    [Fact]
    public async Task UpdateAsync_WhileListDescriptorsIsPending_AppliesIncomingType()
    {
        var expressions = new DeferredExpressionService();
        Services.AddSingleton<IExpressionService>(expressions);

        var module = JSInterop.SetupModule(StudioCodeEditor.MonacoReadyModulePath);
        Task? pendingUpdate = null;

        module.AddInvocationHandler(new WaitForMonacoThenInspectHandler(() =>
        {
            var editor = _host?.Editor;
            Assert.NotNull(editor);

            pendingUpdate = editor.UpdateAsync(new Expression("Liquid", "{{ x }}"));
            expressions.Complete();
            return Task.CompletedTask;
        }));

        Render<MudPopoverProvider>();
        var cut = Render<ExpressionEditorHost>(parameters => parameters
            .Add(x => x.Expression, new Expression("JavaScript", "old"))
            .Add(x => x.Captured, host => _host = host));

        Assert.NotNull(pendingUpdate);
        await pendingUpdate;

        Assert.Equal("Liquid", cut.FindComponent<MudMenu>().Instance.Label);
        Assert.True(cut.FindComponent<StudioCodeEditor>().Instance.IsReady);
    }

    private sealed class ExpressionEditorHost : ComponentBase
    {
        public ExpressionEditor? Editor { get; private set; }
        public Expression? LastChanged { get; private set; }

        [Parameter] public Expression? Expression { get; set; }
        [Parameter] public Action<ExpressionEditorHost>? Captured { get; set; }

        protected override void OnInitialized() => Captured?.Invoke(this);

        private async Task OnExpressionChanged(Expression? value)
        {
            LastChanged = value;
            Expression = value;
            await InvokeAsync(StateHasChanged);
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<ExpressionEditor>(0);
            builder.AddAttribute(1, nameof(ExpressionEditor.Expression), Expression);
            builder.AddAttribute(2, nameof(ExpressionEditor.ExpressionChanged), OnExpressionChanged);
            builder.AddAttribute(3, nameof(ExpressionEditor.ChildContent), (RenderFragment)(_ => { }));
            builder.AddComponentReferenceCapture(4, value => Editor = (ExpressionEditor)value);
            builder.CloseComponent();
        }
    }

    private sealed class WaitForMonacoThenInspectHandler : JSRuntimeInvocationHandler
    {
        private readonly Func<Task> _onWaiting;

        public WaitForMonacoThenInspectHandler(Func<Task> onWaiting)
            : base(invocation => string.Equals(invocation.Identifier, "waitForMonaco", StringComparison.Ordinal), isCatchAllHandler: false)
        {
            _onWaiting = onWaiting;
        }

        protected override async Task<IJSVoidResult> HandleAsync(JSRuntimeInvocation invocation)
        {
            var task = base.HandleAsync(invocation);
            await _onWaiting();
            SetVoidResult();
            return await task;
        }
    }

    private sealed class StubExpressionService : IExpressionService
    {
        private static readonly ExpressionDescriptor[] Descriptors =
        [
            new("JavaScript", "JavaScript") { Properties = { ["MonacoLanguage"] = "javascript" } },
            new("Liquid", "Liquid") { Properties = { ["MonacoLanguage"] = "liquid" } }
        ];

        public Task<IEnumerable<ExpressionDescriptor>> ListDescriptorsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IEnumerable<ExpressionDescriptor>>(Descriptors);

        public Task<ExpressionDescriptor?> GetByTypeAsync(string type, CancellationToken cancellationToken = default) =>
            Task.FromResult(Descriptors.FirstOrDefault(x => x.Type == type));
    }

    private sealed class DeferredExpressionService : IExpressionService
    {
        private readonly TaskCompletionSource _ready = new();
        private static readonly ExpressionDescriptor[] Descriptors =
        [
            new("JavaScript", "JavaScript") { Properties = { ["MonacoLanguage"] = "javascript" } },
            new("Liquid", "Liquid") { Properties = { ["MonacoLanguage"] = "liquid" } }
        ];

        public void Complete() => _ready.TrySetResult();

        public async Task<IEnumerable<ExpressionDescriptor>> ListDescriptorsAsync(CancellationToken cancellationToken = default)
        {
            await _ready.Task;
            return Descriptors;
        }

        public Task<ExpressionDescriptor?> GetByTypeAsync(string type, CancellationToken cancellationToken = default) =>
            Task.FromResult(Descriptors.FirstOrDefault(x => x.Type == type));
    }

    private sealed class StubUiHintService : IUIHintService
    {
        public IUIHintHandler GetHandler(string uiHint) => throw new NotSupportedException();
    }

    private sealed class UnusedBackend : IBackendApiClientProvider
    {
        public Uri Url => new("https://localhost/");

        public ValueTask<T> GetApiAsync<T>(CancellationToken cancellationToken = default) where T : class =>
            throw new NotSupportedException();
    }
}
