namespace Elsa.Studio.Extensions;

/// <summary>
/// Identifies BlazorMonaco lookups that run after the JS editor was disposed or never registered.
/// </summary>
internal static class MonacoEditorExceptionExtensions
{
    internal const string MissingEditorMessage = "Couldn't find the editor with id:";

    /// <summary>
    /// Whether the exception is BlazorMonaco reporting that the editor id is gone from its JS registry.
    /// </summary>
    public static bool IsMissingMonacoEditor(this Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current.Message.Contains(MissingEditorMessage, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
