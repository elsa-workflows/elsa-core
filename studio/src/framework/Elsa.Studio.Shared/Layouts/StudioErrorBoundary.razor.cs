using Elsa.Studio.Extensions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace Elsa.Studio.Layouts;

/// <summary>
/// Recovers from a disposed Monaco editor lookup so that JSException cannot replace the studio shell with the error banner.
/// </summary>
public sealed partial class StudioErrorBoundary
{
    [Inject] private ILogger<StudioErrorBoundary> Logger { get; set; } = default!;

    /// <inheritdoc />
    protected override Task OnErrorAsync(Exception exception)
    {
        if (exception.IsMissingMonacoEditor())
            Logger.LogDebug(exception, "Ignoring a disposed Monaco editor lookup so the studio shell stays available.");

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override void OnAfterRender(bool firstRender)
    {
        // ErrorBoundaryBase assigns CurrentException after OnErrorAsync, so Recover() has to wait until that render completes.
        if (CurrentException is not null && CurrentException.IsMissingMonacoEditor())
            Recover();
    }
}
