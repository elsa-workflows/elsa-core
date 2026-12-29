using Bunit;
using Elsa.Studio.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.JSInterop;
using Xunit;

namespace Elsa.Studio.Core.Tests.Components;

/// <summary>
/// Studio waits until the Monaco AMD bundle has defined <c>window.monaco</c> before BlazorMonaco
/// creates an editor. Otherwise <c>create</c> returns without registering one and
/// <c>SetEventListeners</c> throws <c>Couldn't find the editor with id</c>.
/// </summary>
public sealed class StudioCodeEditorTests : BunitContext, IAsyncLifetime
{
    public StudioCodeEditorTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public void FirstRender_WaitsForMonacoBeforeCreatingTheEditor()
    {
        var module = JSInterop.SetupModule(StudioCodeEditor.MonacoReadyModulePath);
        module.SetupVoid("waitForMonaco", StudioCodeEditor.MonacoReadyTimeoutMs).SetVoidResult();

        var cut = Render<StudioCodeEditor>(parameters => parameters.Add(x => x.Id, "monaco-editor-test"));

        Assert.True(cut.Instance.IsReady);
        Assert.Contains(module.Invocations, invocation => invocation.Identifier == "waitForMonaco");

        var identifiers = JSInterop.Invocations.Select(invocation => invocation.Identifier).ToList();
        var waitIndex = identifiers.IndexOf("waitForMonaco");
        var createIndex = identifiers.FindIndex(identifier =>
            identifier.Contains("create", StringComparison.OrdinalIgnoreCase));

        Assert.True(waitIndex >= 0, "waitForMonaco was not invoked.");
        Assert.True(createIndex > waitIndex, "The editor was created before Monaco was reported ready.");
    }

    [Fact]
    public void FirstRender_SurfacesAnErrorWhenMonacoNeverLoads()
    {
        var module = JSInterop.SetupModule(StudioCodeEditor.MonacoReadyModulePath);
        module.SetupVoid("waitForMonaco", StudioCodeEditor.MonacoReadyTimeoutMs)
            .SetException(new JSException(
                "Monaco editor script did not load. Ensure editor.main.js is included in the host page."));

        var exception = Assert.Throws<JSException>(() =>
            Render<StudioCodeEditor>(parameters => parameters.Add(x => x.Id, "monaco-editor-test")));

        Assert.Contains("Monaco editor script did not load", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(JSInterop.Invocations, invocation =>
            invocation.Identifier.Contains("create", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FirstRender_IsReadyBeforeOnDidInit()
    {
        var module = JSInterop.SetupModule(StudioCodeEditor.MonacoReadyModulePath);
        module.SetupVoid("waitForMonaco", StudioCodeEditor.MonacoReadyTimeoutMs).SetVoidResult();

        var cut = Render<ReadyDuringInitHost>();

        Assert.True(cut.Instance.ReadyDuringInit);
        Assert.True(cut.FindComponent<StudioCodeEditor>().Instance.IsReady);
    }

    private sealed class ReadyDuringInitHost : ComponentBase
    {
        private StudioCodeEditor? _editor;

        public bool ReadyDuringInit { get; private set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<StudioCodeEditor>(0);
            builder.AddAttribute(1, nameof(StudioCodeEditor.Id), "monaco-editor-test");
            builder.AddAttribute(2, nameof(StudioCodeEditor.OnDidInit), EventCallback.Factory.Create(this, OnInit));
            builder.AddComponentReferenceCapture(3, value => _editor = (StudioCodeEditor)value);
            builder.CloseComponent();
        }

        private Task OnInit()
        {
            ReadyDuringInit = _editor is { IsReady: true };
            return Task.CompletedTask;
        }
    }
}
