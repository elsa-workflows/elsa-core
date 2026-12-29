using System.Runtime.ExceptionServices;
using BlazorMonaco.Editor;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Elsa.Studio.Components;

/// <summary>
/// A <see cref="StandaloneCodeEditor"/> that waits until the Monaco AMD bundle has defined
/// <c>window.monaco</c> before creating the editor. BlazorMonaco 3.4.0's <c>create</c> returns
/// without registering an editor when Monaco is still loading, and the following
/// <c>SetEventListeners</c> call then throws <c>Couldn't find the editor with id</c>.
/// </summary>
public class StudioCodeEditor : StandaloneCodeEditor
{
    /// <summary>
    /// How long to wait for the host page's Monaco AMD modules before failing.
    /// </summary>
    public const int MonacoReadyTimeoutMs = 15_000;

    /// <summary>
    /// JS module that polls for <c>window.monaco</c>.
    /// </summary>
    public const string MonacoReadyModulePath = "./_content/Elsa.Studio.Shared/js/monacoReady.js";

    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;

    /// <summary>
    /// True only after the JS editor has been created. Callers should skip or disable
    /// <c>GetValue</c>/<c>GetModel</c>/<c>UpdateOptions</c> until this is true.
    /// </summary>
    public bool IsReady { get; private set; }

    /// <summary>
    /// Raised when <see cref="IsReady"/> changes so parents can re-enable controls and
    /// apply state that arrived while Monaco was still loading.
    /// </summary>
    [Parameter]
    public EventCallback<bool> IsReadyChanged { get; set; }

    /// <inheritdoc />
    public override void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        IsReady = false;
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _ = InitializeWhenMonacoIsReadyAsync();
            return Task.CompletedTask;
        }

        if (!IsReady)
            return Task.CompletedTask;

        return base.OnAfterRenderAsync(firstRender);
    }

    private async Task InitializeWhenMonacoIsReadyAsync()
    {
        try
        {
            await WaitUntilMonacoIsReadyAsync();
            if (_disposed)
                return;

            await InvokeAsync(async () =>
            {
                if (_disposed)
                    return;

                await base.OnAfterRenderAsync(true);
                if (_disposed)
                    return;

                IsReady = true;
                await IsReadyChanged.InvokeAsync(true);
            });
        }
        catch (JSDisconnectedException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            try
            {
                await InvokeAsync(() => ExceptionDispatchInfo.Capture(exception).Throw());
            }
            catch (ObjectDisposedException)
            {
            }
            catch (JSDisconnectedException)
            {
            }
        }
    }

    private async Task WaitUntilMonacoIsReadyAsync()
    {
        var module = await JsRuntime.InvokeAsync<IJSObjectReference>("import", _lifetime.Token, MonacoReadyModulePath);
        try
        {
            await module.InvokeVoidAsync("waitForMonaco", _lifetime.Token, MonacoReadyTimeoutMs);
        }
        finally
        {
            await module.DisposeAsync();
        }
    }
}
