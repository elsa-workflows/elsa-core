using System.Reflection;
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

public sealed class CodeViewReadinessTests : BunitContext, IAsyncLifetime
{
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
    public async Task Apply_WhileWaitForMonacoIsPending_DoesNotReadTheEditor()
    {
        var wait = SetupPendingWaitForMonaco();
        var applied = false;
        var cut = RenderCodeView("""{"id":"wf"}""", _ =>
        {
            applied = true;
            return Task.CompletedTask;
        });

        Assert.False(cut.FindComponent<StudioCodeEditor>().Instance.IsReady);
        Assert.True(IsDisabled(cut.Find(".code-view-apply")));
        Assert.True(IsDisabled(cut.Find(".code-view-auto-apply")));

        await cut.InvokeAsync(() => InvokeApplyAsync(cut.Instance));

        Assert.False(applied);
        Assert.Equal(0, CountInvocations("getValue"));

        wait.SetVoidResult();
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<StudioCodeEditor>().Instance.IsReady));
        cut.WaitForAssertion(() => Assert.False(IsDisabled(cut.Find(".code-view-apply"))));
    }

    [Fact]
    public async Task UpdateCodeViewFromEditorAsync_WhileWaitForMonacoIsPending_WritesWhenReady()
    {
        var wait = SetupPendingWaitForMonaco();
        var cut = RenderCodeView("""{"id":"original"}""");

        await cut.Instance.UpdateCodeViewFromEditorAsync("""{"id":"from-properties"}""");
        Assert.Equal(0, CountInvocations("getModel"));
        Assert.Equal("""{"id":"from-properties"}""", GetPendingJson(cut.Instance));

        wait.SetVoidResult();
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<StudioCodeEditor>().Instance.IsReady));
        cut.WaitForAssertion(() => Assert.Null(GetPendingJson(cut.Instance)));
    }

    private JSRuntimeInvocationHandler SetupPendingWaitForMonaco()
    {
        var module = JSInterop.SetupModule(StudioCodeEditor.MonacoReadyModulePath);
        return module.SetupVoid("waitForMonaco", StudioCodeEditor.MonacoReadyTimeoutMs);
    }

    private IRenderedComponent<CodeView> RenderCodeView(string json, Func<WorkflowDefinition, Task>? apply = null)
    {
        Render<MudPopoverProvider>();
        return Render<CodeView>(parameters => parameters
            .Add(x => x.WorkflowDefinitionSerialized, json)
            .Add(x => x.ApplyWorkflowDefinition, apply));
    }

    private int CountInvocations(string identifier) =>
        JSInterop.Invocations.Count(invocation =>
            invocation.Identifier.Contains(identifier, StringComparison.OrdinalIgnoreCase));

    private static Task InvokeApplyAsync(CodeView view)
    {
        var method = typeof(CodeView).GetMethod("OnApplyClicked", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (Task)method.Invoke(view, null)!;
    }

    private static string? GetPendingJson(CodeView view)
    {
        var field = typeof(CodeView).GetField("_pendingJson", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (string?)field.GetValue(view);
    }

    private static bool IsDisabled(AngleSharp.Dom.IElement element) =>
        HasDisabledMarker(element)
        || element.QuerySelector("[disabled], [aria-disabled='true'], .mud-disabled, .mud-input-control-readonly") is not null;

    private static bool HasDisabledMarker(AngleSharp.Dom.IElement element) =>
        element.HasAttribute("disabled")
        || string.Equals(element.GetAttribute("aria-disabled"), "true", StringComparison.OrdinalIgnoreCase)
        || element.ClassList.Contains("mud-disabled")
        || element.ClassList.Contains("mud-input-control-readonly");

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
