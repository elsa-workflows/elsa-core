using Elsa.Studio.Contracts;
using MudBlazor;

namespace Elsa.Studio.Security.Services;

/// <summary>
/// Stops a mutation that started against one backend from writing after an environment switch.
/// </summary>
internal static class BackendBoundWrite
{
    public const string AbortedMessage = "The environment changed. The change was not saved.";

    public static string CaptureUrl(IBackendApiClientProvider backend) => backend.Url.AbsoluteUri;

    public static bool StillOnCapturedBackend(IBackendApiClientProvider backend, string capturedUrl) =>
        string.Equals(capturedUrl, backend.Url.AbsoluteUri, StringComparison.Ordinal);

    public static bool TryAbort(IBackendApiClientProvider backend, string capturedUrl, ISnackbar snackbar)
    {
        if (StillOnCapturedBackend(backend, capturedUrl))
        {
            return false;
        }

        snackbar.Add(AbortedMessage, Severity.Info);
        return true;
    }
}
