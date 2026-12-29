using Bunit;
using Elsa.Studio.Components;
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
        cut.WaitForAssertion(() => Assert.True(cut.Instance.IsReady));

        Assert.Contains(module.Invocations, invocation => invocation.Identifier == "waitForMonaco");

        var identifiers = JSInterop.Invocations.Select(invocation => invocation.Identifier).ToList();
        var waitIndex = identifiers.IndexOf("waitForMonaco");
        var createIndex = identifiers.FindIndex(identifier =>
            identifier.Contains("create", StringComparison.OrdinalIgnoreCase));

        Assert.True(waitIndex >= 0, "waitForMonaco was not invoked.");
        Assert.True(createIndex > waitIndex, "The editor was created before Monaco was reported ready.");
    }

    [Fact]
    public void FirstRender_DoesNotCreateTheEditorWhenMonacoNeverLoads()
    {
        var module = JSInterop.SetupModule(StudioCodeEditor.MonacoReadyModulePath);
        module.SetupVoid("waitForMonaco", StudioCodeEditor.MonacoReadyTimeoutMs)
            .SetException(new JSException(
                "Monaco editor script did not load. Ensure editor.main.js is included in the host page."));

        var cut = Render<StudioCodeEditor>(parameters => parameters.Add(x => x.Id, "monaco-editor-test"));

        Assert.Contains(module.Invocations, invocation => invocation.Identifier == "waitForMonaco");
        Assert.False(cut.Instance.IsReady);
        Assert.DoesNotContain(JSInterop.Invocations, invocation =>
            invocation.Identifier.Contains("create", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FirstRender_LeavesTheEditorNotReadyWhileWaitForMonacoIsPending()
    {
        var module = JSInterop.SetupModule(StudioCodeEditor.MonacoReadyModulePath);
        var wait = module.SetupVoid("waitForMonaco", StudioCodeEditor.MonacoReadyTimeoutMs);

        var cut = Render<StudioCodeEditor>(parameters => parameters.Add(x => x.Id, "monaco-editor-test"));

        Assert.False(cut.Instance.IsReady);
        Assert.DoesNotContain(JSInterop.Invocations, invocation =>
            invocation.Identifier.Contains("create", StringComparison.OrdinalIgnoreCase));

        wait.SetVoidResult();
        cut.WaitForAssertion(() => Assert.True(cut.Instance.IsReady));
        Assert.Contains(JSInterop.Invocations, invocation =>
            invocation.Identifier.Contains("create", StringComparison.OrdinalIgnoreCase));
    }
}
