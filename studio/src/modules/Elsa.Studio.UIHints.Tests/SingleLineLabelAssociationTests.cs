using AngleSharp.Dom;
using Bunit;
using Elsa.Api.Client.Resources.ActivityDescriptors.Models;
using Elsa.Api.Client.Resources.Scripting.Models;
using Elsa.Api.Client.Shared.Models;
using Elsa.Studio.Components;
using Elsa.Studio.DomInterop.Contracts;
using Elsa.Studio.Localization;
using Elsa.Studio.Models;
using Elsa.Studio.Testing;
using Elsa.Studio.UIHints.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Xunit;

namespace Elsa.Studio.UIHints.Tests;

/// <summary>
/// The visible SingleLine label must name the nested editable input, including after a rerender
/// and when the field is read-only.
/// </summary>
public sealed class SingleLineLabelAssociationTests : BunitContext, IAsyncLifetime
{
    public SingleLineLabelAssociationTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton<ILocalizer, TestLocalizer>();
        Services.AddSingleton<IClipboard, ClipboardStub>();
        ComponentFactories.Add(type => type == typeof(ExpressionInput), _ => new ExpressionInputStandIn());
        Render<MudPopoverProvider>();
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact(DisplayName = "The Text label's for attribute matches the inner textbox id")]
    public void LabelFor_MatchesTheInnerInputId()
    {
        var cut = RenderEditor("hello");

        AssertLabelNamesTheInnerInput(cut, "Text", "hello");
    }

    [Fact(DisplayName = "The association stays the same after a rerender and a value change")]
    public void LabelFor_SurvivesRerenderAndValueChange()
    {
        var cut = RenderEditor("hello");
        var inputId = AssertLabelNamesTheInnerInput(cut, "Text", "hello").Id;

        cut.Render(parameters => parameters.Add(x => x.EditorContext, NewContext("updated")));

        Assert.Equal(inputId, AssertLabelNamesTheInnerInput(cut, "Text", "updated").Id);
    }

    [Fact(DisplayName = "The association holds across a read-only transition")]
    public void LabelFor_SurvivesReadOnlyTransition()
    {
        var cut = RenderEditor("locked");
        var inputId = AssertLabelNamesTheInnerInput(cut, "Text", "locked").Id;

        cut.Render(parameters => parameters.Add(x => x.EditorContext, NewContext("locked", readOnly: true)));

        var readOnlyInput = AssertLabelNamesTheInnerInput(cut, "Text", "locked");
        Assert.Equal(inputId, readOnlyInput.Id);
        Assert.True(readOnlyInput.HasAttribute("readonly") || readOnlyInput.HasAttribute("disabled"));

        cut.Render(parameters => parameters.Add(x => x.EditorContext, NewContext("locked")));

        var editableAgain = AssertLabelNamesTheInnerInput(cut, "Text", "locked");
        Assert.Equal(inputId, editableAgain.Id);
        Assert.False(editableAgain.HasAttribute("readonly"));
        Assert.False(editableAgain.HasAttribute("disabled"));
    }

    private IRenderedComponent<SingleLine> RenderEditor(string value, bool readOnly = false)
    {
        return Render<SingleLine>(parameters => parameters.Add(x => x.EditorContext, NewContext(value, readOnly)));
    }

    private static DisplayInputEditorContext NewContext(string value, bool readOnly = false)
    {
        return new DisplayInputEditorContext
        {
            InputDescriptor = new InputDescriptor
            {
                Name = "Text",
                DisplayName = "Text",
                IsWrapped = true
            },
            Value = new WrappedInput { Expression = Expression.CreateLiteral(value) },
            IsReadOnly = readOnly,
            OnValueChanged = _ => Task.CompletedTask
        };
    }

    private static IElement AssertLabelNamesTheInnerInput(IRenderedComponent<SingleLine> cut, string labelText, string expectedValue)
    {
        var label = cut.FindAll("label").Single(element => element.TextContent.Contains(labelText, StringComparison.Ordinal));
        var inputId = label.GetAttribute("for");

        Assert.False(string.IsNullOrWhiteSpace(inputId));

        var input = cut.Find($"#{CssEscape(inputId)}");
        Assert.Equal("INPUT", input.NodeName);
        Assert.Equal(expectedValue, input.GetAttribute("value") ?? input.GetAttribute("Value") ?? string.Empty);

        return input;
    }

    private static string CssEscape(string id)
    {
        return id.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(".", "\\.", StringComparison.Ordinal);
    }

    private sealed class ClipboardStub : IClipboard
    {
        public Task CopyText(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>Stands in for the real ExpressionInput, which needs Monaco and a browser, and shows only its content.</summary>
    private sealed class ExpressionInputStandIn : ComponentBase
    {
        [Parameter] public DisplayInputEditorContext EditorContext { get; set; } = null!;
        [Parameter] public RenderFragment ChildContent { get; set; } = null!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.AddContent(0, ChildContent);
        }
    }
}
