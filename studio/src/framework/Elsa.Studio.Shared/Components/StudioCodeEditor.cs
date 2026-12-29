using BlazorMonaco.Editor;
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

    /// <inheritdoc />
    public override void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            try
            {
                await WaitUntilMonacoIsReadyAsync();
            }
            catch (JSDisconnectedException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_disposed)
                return;
        }

        await base.OnAfterRenderAsync(firstRender);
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
