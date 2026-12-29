using Elsa.Studio.Extensions;
using Microsoft.JSInterop;
using Xunit;

namespace Elsa.Studio.Core.Tests.Errors;

public sealed class MonacoEditorExceptionExtensionsTests
{
    [Fact]
    public void ABlazorMonacoMissingEditorLookup_IsRecognized()
    {
        var exception = new JSException("Couldn't find the editor with id: monaco-editor-abc editors.length: 0");

        Assert.True(exception.IsMissingMonacoEditor());
    }

    [Fact]
    public void AWrappedMissingEditorLookup_IsRecognized()
    {
        var exception = new InvalidOperationException(
            "render failed",
            new JSException("Couldn't find the editor with id: monaco-editor-abc editors.length: 0"));

        Assert.True(exception.IsMissingMonacoEditor());
    }

    [Fact]
    public void AnUnrelatedJsException_IsNotRecognized()
    {
        Assert.False(new JSException("Unexpected script failure").IsMissingMonacoEditor());
        Assert.False(new InvalidOperationException("boom").IsMissingMonacoEditor());
    }
}
