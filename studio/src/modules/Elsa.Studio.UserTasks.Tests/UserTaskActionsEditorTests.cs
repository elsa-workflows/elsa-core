using System.Text.Json;
using System.Text.Json.Nodes;
using Bunit;
using Elsa.Api.Client.Resources.ActivityDescriptors.Models;
using Elsa.Api.Client.Resources.Scripting.Models;
using Elsa.Api.Client.Shared.Models;
using Elsa.Studio.Components;
using Elsa.Studio.Localization;
using Elsa.Studio.Models;
using Elsa.Studio.Testing;
using Elsa.Studio.UserTasks.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Xunit;

namespace Elsa.Studio.UserTasks.Tests;

/// <summary>
/// Covers the actions editor: what it shows for the stored value, what it writes and refuses to write, and what it
/// keeps when the parent renders it again.
/// </summary>
public sealed class UserTaskActionsEditorTests : BunitContext, IAsyncLifetime
{
    // What the server returns after a save: the array as JSON text.
    private const string Stored = """[{"key":"approved","label":"Approve"},{"key":"rejected"}]""";

    private readonly List<WrappedInput> _writes = [];

    public UserTaskActionsEditorTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<ILocalizer, TestLocalizer>();
        ComponentFactories.Add(type => type == typeof(ExpressionInput), _ => new ExpressionInputStandIn());
        Render<MudPopoverProvider>();
    }

    // MudBlazor's popover service can only be disposed asynchronously.
    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact(DisplayName = "Shows one row per stored action; an empty label shows the key")]
    public void ShowsTheStoredActions()
    {
        var cut = RenderEditor(Stored);

        var rows = cut.FindAll("tbody tr");
        Assert.Equal(2, rows.Count);
        Assert.Contains("approved", rows[0].TextContent);
        Assert.Contains("Approve", rows[0].TextContent);
        Assert.Contains("rejected", rows[1].TextContent);
        Assert.Empty(_writes);
    }

    [Fact(DisplayName = "An empty list shows the note about the default Complete action")]
    public void EmptyList_ShowsTheNote()
    {
        var cut = RenderEditor("[]");

        Assert.Contains("default Complete action", cut.Find("[data-testid='user-task-actions-empty']").TextContent);
    }

    [Fact(DisplayName = "Adding an action starts an edit and writes nothing until it is confirmed")]
    public void Add_StartsAnEditWithTheFirstFreeKey()
    {
        var cut = RenderEditor("""[{"key":"Action1"},{"key":"action3"}]""");

        cut.Find("[data-testid='user-task-actions-add']").Click();

        cut.WaitForAssertion(() => Assert.Equal("Action2", cut.FindAll("tbody input")[0].GetAttribute("value")));
        Assert.Empty(_writes);
    }

    [Fact(DisplayName = "While a row is being edited, add, remove and reorder are disabled")]
    public void WhileEditing_OtherActionsAreDisabled()
    {
        var cut = RenderEditor(Stored);

        StartEditing(cut, 0);

        Assert.True(cut.Find("[data-testid='user-task-actions-add']").HasAttribute("disabled"));
        Assert.All(cut.FindAll("tbody button[title='Remove'], tbody button[title='Move up'], tbody button[title='Move down']"), x => Assert.True(x.HasAttribute("disabled")));
    }

    [Fact(DisplayName = "While a new row is open, another row cannot enter edit mode, and nothing invalid is written")]
    public void NewRowOpen_AnotherRowCannotBeEdited()
    {
        var cut = RenderEditor(Stored);

        cut.Find("[data-testid='user-task-actions-add']").Click();
        cut.WaitForAssertion(() => Assert.Equal(1, RowsInEditMode(cut)));
        cut.FindAll("tbody input")[0].Change("approved");

        // The other row's edit button is the first button of its row.
        cut.FindAll("tbody tr")[1].QuerySelector("button")!.Click();

        Assert.Equal(1, RowsInEditMode(cut));
        Assert.Equal("approved", cut.FindAll("tbody input")[0].GetAttribute("value"));
        Assert.Equal(3, cut.FindAll("tbody tr").Count);
        Commit(cut);

        cut.WaitForAssertion(() => Assert.Single(Services.GetRequiredService<ISnackbar>().ShownSnackbars));
        Assert.Empty(_writes);
        Assert.Equal(2, cut.FindAll("tbody tr").Count);
    }

    [Fact(DisplayName = "Confirming a key that repeats another one, in another case, is refused and nothing is written")]
    public void DuplicateKey_IsRefused()
    {
        var cut = RenderEditor(Stored);

        StartEditing(cut, 1);
        cut.FindAll("tbody input")[0].Change("APPROVED");
        Commit(cut);

        cut.WaitForAssertion(() => Assert.Single(Services.GetRequiredService<ISnackbar>().ShownSnackbars));
        Assert.Empty(_writes);
        Assert.Equal(2, cut.FindAll("tbody tr").Count);
        Assert.Contains("rejected", cut.FindAll("tbody tr")[1].TextContent);
    }

    [Theory(DisplayName = "Confirming an empty or reserved key is refused")]
    [InlineData("  ")]
    [InlineData("Timeout")]
    [InlineData("cancelled")]
    public void InvalidKey_IsRefused(string key)
    {
        var cut = RenderEditor(Stored);

        StartEditing(cut, 0);
        cut.FindAll("tbody input")[0].Change(key);
        Commit(cut);

        cut.WaitForAssertion(() => Assert.Single(Services.GetRequiredService<ISnackbar>().ShownSnackbars));
        Assert.Empty(_writes);
    }

    [Fact(DisplayName = "Confirming a valid edit writes the whole list, trimmed, as a Literal array")]
    public void ValidEdit_WritesTheList()
    {
        var cut = RenderEditor(Stored);

        StartEditing(cut, 1);
        cut.FindAll("tbody input")[0].Change(" declined ");
        cut.FindAll("tbody input")[1].Change(" Decline ");
        Commit(cut);

        cut.WaitForAssertion(() => Assert.Single(_writes));
        Assert.Equal("Literal", _writes[0].Expression.Type);
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""[{"key":"approved","label":"Approve"},{"key":"declined","label":"Decline"}]"""),
            AsJson(_writes[0])));
    }

    [Fact(DisplayName = "Confirming a row trims only that row; the others are written as stored")]
    public void ValidEdit_TrimsOnlyTheConfirmedRow()
    {
        var cut = RenderEditor("""[{"key":"a ","label":" A "},{"key":"b "}]""");

        StartEditing(cut, 1);
        cut.FindAll("tbody input")[0].Change(" c ");
        cut.FindAll("tbody input")[1].Change(" C ");
        Commit(cut);

        cut.WaitForAssertion(() => Assert.Single(_writes));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"key":"a ","label":" A "},{"key":"c","label":"C"}]"""), AsJson(_writes[0])));
    }

    [Fact(DisplayName = "With a and A stored, changing only the label of a writes, and the loaded-data alert stays")]
    public void StoredDuplicate_LabelEditIsAllowed()
    {
        var cut = RenderEditor("""[{"key":"a"},{"key":"A"}]""");
        Assert.Contains("used more than once", cut.Find("[data-testid='user-task-actions-problems']").TextContent);

        StartEditing(cut, 0);
        cut.FindAll("tbody input")[1].Change("First");
        Commit(cut);

        cut.WaitForAssertion(() => Assert.Single(_writes));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"key":"a","label":"First"},{"key":"A"}]"""), AsJson(_writes[0])));
        cut.WaitForAssertion(() => Assert.Contains("used more than once", cut.Find("[data-testid='user-task-actions-problems']").TextContent));
    }

    [Fact(DisplayName = "Removing and reordering write the list at once")]
    public void RemoveAndMove_WriteAtOnce()
    {
        var cut = RenderEditor(Stored);

        cut.FindAll("tbody button[title='Move down']")[0].Click();
        cut.WaitForAssertion(() => Assert.Single(_writes));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"key":"rejected"},{"key":"approved","label":"Approve"}]"""), AsJson(_writes[0])));

        cut.FindAll("tbody button[title='Remove']")[0].Click();
        cut.WaitForAssertion(() => Assert.Equal(2, _writes.Count));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"key":"approved","label":"Approve"}]"""), AsJson(_writes[1])));
    }

    [Fact(DisplayName = "The first row cannot move up and the last cannot move down")]
    public void MoveButtons_AreDisabledAtTheEnds()
    {
        var cut = RenderEditor(Stored);

        Assert.True(cut.FindAll("tbody button[title='Move up']")[0].HasAttribute("disabled"));
        Assert.True(cut.FindAll("tbody button[title='Move down']")[1].HasAttribute("disabled"));
    }

    [Fact(DisplayName = "A new expression from the parent in the middle of an edit keeps the edit and is not read")]
    public void NewExpressionDuringAnEdit_KeepsTheEdit()
    {
        var cut = RenderEditor(Stored);

        StartEditing(cut, 0);
        cut.FindAll("tbody input")[1].Change("Changed");
        cut.Render(parameters => parameters.Add(x => x.EditorContext, NewContext(Literal("""[{"key":"other"}]"""))));

        Assert.Equal("Changed", cut.FindAll("tbody input")[1].GetAttribute("value"));
        Assert.Equal(2, cut.FindAll("tbody tr").Count);
        Assert.DoesNotContain("other", cut.Markup);

        // What the edit confirms is the list that was being edited, not the one the parent sent.
        Commit(cut);
        cut.WaitForAssertion(() => Assert.Single(_writes));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"key":"approved","label":"Changed"},{"key":"rejected"}]"""), AsJson(_writes[0])));
    }

    [Fact(DisplayName = "A new expression from the parent is read when no row is being edited")]
    public void NewExpressionWithoutAnEdit_IsRead()
    {
        var cut = RenderEditor(Stored);

        cut.Render(parameters => parameters.Add(x => x.EditorContext, NewContext(Literal("""[{"key":"other"}]"""))));

        var rows = cut.FindAll("tbody tr");
        Assert.Single(rows);
        Assert.Contains("other", rows[0].TextContent);
    }

    [Theory(DisplayName = "Switching the syntax away and back in the middle of an edit drops the edit and leaves the editor usable")]
    [InlineData(false)]
    [InlineData(true)]
    public void SyntaxSwitchedDuringAnEdit_ResetsTheEdit(bool newRow)
    {
        var cut = RenderEditor(Stored);

        if (newRow)
            StartNewRow(cut, "fresh");
        else
        {
            StartEditing(cut, 0);
            cut.FindAll("tbody input")[1].Change("Changed");
        }

        // Like the real input, the stand-in drops its content for a script syntax and shows it again for the default one.
        cut.Render(parameters => parameters.Add(x => x.EditorContext, NewContext(new Expression { Type = "JavaScript", Value = Stored })));
        Assert.Empty(cut.FindAll("table"));
        cut.Render(parameters => parameters.Add(x => x.EditorContext, NewContext(Literal(Stored))));

        var rows = cut.FindAll("tbody tr");
        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain("Changed", cut.Markup);
        Assert.DoesNotContain("fresh", cut.Markup);
        Assert.False(cut.Find("[data-testid='user-task-actions-add']").HasAttribute("disabled"));
        Assert.Equal(0, RowsInEditMode(cut));

        // A new edit works and writes the list that was stored, not the abandoned edit.
        StartEditing(cut, 1);
        cut.FindAll("tbody input")[1].Change("Decline");
        Commit(cut);
        cut.WaitForAssertion(() => Assert.Single(_writes));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"key":"approved","label":"Approve"},{"key":"rejected","label":"Decline"}]"""), AsJson(_writes[0])));
    }

    [Fact(DisplayName = "A failing save shows a generic message without technical detail")]
    public void FailingSave_ShowsAGenericMessage()
    {
        var context = NewContext(Literal(Stored));
        context.OnValueChanged = _ => throw new InvalidOperationException("secret technical detail");
        var cut = Render<UserTaskActionsEditor>(parameters => parameters.Add(x => x.EditorContext, context));

        StartEditing(cut, 1);
        cut.FindAll("tbody input")[1].Change("Decline");
        Commit(cut);

        var snackbars = Services.GetRequiredService<ISnackbar>().ShownSnackbars;
        cut.WaitForAssertion(() => Assert.Single(snackbars));
        Assert.DoesNotContain("secret", snackbars.Single().Message.ToString());
    }

    [Theory(DisplayName = "A failing move or remove shows a generic message and leaves the rows as stored")]
    [InlineData("Move down", 0)]
    [InlineData("Move up", 1)]
    [InlineData("Remove", 0)]
    public void FailingMoveOrRemove_KeepsTheRowsAndShowsAGenericMessage(string button, int row)
    {
        var stored = Literal(Stored);
        var context = NewContext(stored);
        context.OnValueChanged = _ => throw new InvalidOperationException("secret technical detail");
        var cut = Render<UserTaskActionsEditor>(parameters => parameters.Add(x => x.EditorContext, context));

        cut.FindAll("tbody tr")[row].QuerySelector($"button[title='{button}']")!.Click();

        var snackbars = Services.GetRequiredService<ISnackbar>().ShownSnackbars;
        cut.WaitForAssertion(() => Assert.Single(snackbars));
        Assert.DoesNotContain("secret", snackbars.Single().Message.ToString());
        var rows = cut.FindAll("tbody tr");
        Assert.Equal(2, rows.Count);
        Assert.Contains("approved", rows[0].TextContent);
        Assert.Contains("rejected", rows[1].TextContent);
        Assert.Same(stored, ((WrappedInput)context.Value!).Expression);
    }

    [Theory(DisplayName = "A failing save after a valid commit restores the rows and the expression, and ends the edit")]
    [InlineData(false)]
    [InlineData(true)]
    public void FailingCommit_RestoresTheRowsAndTheExpression(bool newRow)
    {
        var stored = Literal(Stored);
        var context = NewContext(stored);
        context.OnValueChanged = _ => throw new InvalidOperationException("secret technical detail");
        var cut = Render<UserTaskActionsEditor>(parameters => parameters.Add(x => x.EditorContext, context));

        if (newRow)
        {
            StartNewRow(cut, " fresh ");
        }
        else
        {
            StartEditing(cut, 1);
            cut.FindAll("tbody input")[0].Change(" declined ");
            cut.FindAll("tbody input")[1].Change(" Decline ");
        }

        Commit(cut);

        var snackbars = Services.GetRequiredService<ISnackbar>().ShownSnackbars;
        cut.WaitForAssertion(() => Assert.Single(snackbars));
        Assert.DoesNotContain("secret", snackbars.Single().Message.ToString());
        cut.WaitForAssertion(() => Assert.Equal(0, RowsInEditMode(cut)));
        var rows = cut.FindAll("tbody tr");
        Assert.Equal(2, rows.Count);
        Assert.Contains("approved", rows[0].TextContent);
        Assert.Contains("rejected", rows[1].TextContent);
        Assert.DoesNotContain("declined", cut.Markup);
        Assert.DoesNotContain("fresh", cut.Markup);
        Assert.Same(stored, ((WrappedInput)context.Value!).Expression);
        Assert.False(cut.Find("[data-testid='user-task-actions-add']").HasAttribute("disabled"));
    }

    [Theory(DisplayName = "A failing save rolls the activity JSON back to the value it had before")]
    [InlineData("Move down", 0)]
    [InlineData("Remove", 0)]
    public void FailingSave_RestoresTheActivityProperty(string button, int row)
    {
        var context = NewContext(Literal(Stored));
        var before = JsonNode.Parse("""{"typeName":"Literal","expression":{"type":"Literal","value":"before"}}""")!;
        context.Activity = new JsonObject { ["actionDefinitions"] = before.DeepClone(), ["other"] = 1 };
        FailAfterWritingTheActivity(context);
        var cut = Render<UserTaskActionsEditor>(parameters => parameters.Add(x => x.EditorContext, context));

        cut.FindAll("tbody tr")[row].QuerySelector($"button[title='{button}']")!.Click();

        cut.WaitForAssertion(() => Assert.Single(Services.GetRequiredService<ISnackbar>().ShownSnackbars));
        Assert.True(JsonNode.DeepEquals(before, context.Activity["actionDefinitions"]));
        Assert.Equal(1, (int)context.Activity["other"]!);
    }

    [Fact(DisplayName = "A failing first save leaves no property on the activity and no value on the context")]
    public void FailingFirstSave_RemovesThePropertyAndTheValue()
    {
        var context = NewContext(Literal("[]"));
        context.Value = null;
        context.Activity = new JsonObject();
        FailAfterWritingTheActivity(context);
        var cut = Render<UserTaskActionsEditor>(parameters => parameters.Add(x => x.EditorContext, context));

        cut.Find("[data-testid='user-task-actions-add']").Click();
        cut.WaitForAssertion(() => Assert.Equal(1, RowsInEditMode(cut)));
        cut.FindAll("tbody input")[0].Change("fresh");
        Commit(cut);

        cut.WaitForAssertion(() => Assert.Single(Services.GetRequiredService<ISnackbar>().ShownSnackbars));
        Assert.False(context.Activity.ContainsKey("actionDefinitions"));
        Assert.Null(context.Value);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='user-task-actions-empty']")));
    }

    [Fact(DisplayName = "A failing Replace restores the stored value and the alert")]
    public void FailingReplace_RestoresTheRowsAndTheExpression()
    {
        var stored = new Expression { Type = "Literal", Value = "not json" };
        var context = NewContext(stored);
        context.Activity = new JsonObject();
        FailAfterWritingTheActivity(context);
        var cut = Render<UserTaskActionsEditor>(parameters => parameters.Add(x => x.EditorContext, context));

        cut.Find("[data-testid='user-task-actions-replace']").Click();

        cut.WaitForAssertion(() => Assert.Single(Services.GetRequiredService<ISnackbar>().ShownSnackbars));
        Assert.Same(stored, ((WrappedInput)context.Value!).Expression);
        Assert.False(context.Activity.ContainsKey("actionDefinitions"));
        Assert.NotNull(cut.Find("[data-testid='user-task-actions-unreadable']"));
    }

    [Fact(DisplayName = "While a save is in flight, move and remove are disabled")]
    public void WhileSaving_MoveAndRemoveAreDisabled()
    {
        var gate = new TaskCompletionSource();
        var context = NewContext(Literal(Stored));
        context.OnValueChanged = _ => gate.Task;
        var cut = Render<UserTaskActionsEditor>(parameters => parameters.Add(x => x.EditorContext, context));

        cut.FindAll("tbody tr")[0].QuerySelector("button[title='Move down']")!.Click();

        cut.WaitForAssertion(() =>
        {
            Assert.All(cut.FindAll("tbody button[title='Remove'], tbody button[title='Move up'], tbody button[title='Move down']"), x => Assert.True(x.HasAttribute("disabled")));
            Assert.True(cut.Find("[data-testid='user-task-actions-add']").HasAttribute("disabled"));
        });

        gate.SetResult();
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid='user-task-actions-add']").HasAttribute("disabled")));
    }

    private static void FailAfterWritingTheActivity(DisplayInputEditorContext context) =>
        context.OnValueChanged = value =>
        {
            // As InputsTab does: the activity is written before the notification that can fail.
            context.Activity["actionDefinitions"] = JsonSerializer.SerializeToNode(value, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            throw new InvalidOperationException("secret technical detail");
        };

    [Fact(DisplayName = "Confirming a new row with a free key writes the list with it")]
    public void NewRow_IsWrittenWhenConfirmed()
    {
        var cut = RenderEditor(Stored);

        StartNewRow(cut, "fresh");
        Commit(cut);

        cut.WaitForAssertion(() => Assert.Single(_writes));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"key":"approved","label":"Approve"},{"key":"rejected"},{"key":"fresh"}]"""), AsJson(_writes[0])));
    }

    [Fact(DisplayName = "Confirming a new row with a repeated key is refused and the row is dropped")]
    public void NewRow_WithARepeatedKey_IsRefusedAndDropped()
    {
        var cut = RenderEditor(Stored);

        StartNewRow(cut, "APPROVED");
        Commit(cut);

        cut.WaitForAssertion(() => Assert.Single(Services.GetRequiredService<ISnackbar>().ShownSnackbars));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("tbody tr").Count));
        Assert.Empty(_writes);
    }

    [Fact(DisplayName = "Cancelling a new row drops it and writes nothing")]
    public void NewRow_Cancelled_IsDropped()
    {
        var cut = RenderEditor(Stored);

        StartNewRow(cut, "fresh");
        cut.FindAll("tbody tr:has(input) button")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("tbody tr").Count));
        Assert.Empty(_writes);
        Assert.False(cut.Find("[data-testid='user-task-actions-add']").HasAttribute("disabled"));
    }

    [Fact(DisplayName = "A key named Done shows the warning, and saving is still allowed")]
    public void DoneKey_ShowsAWarning()
    {
        var cut = RenderEditor("""[{"key":"Done"}]""");

        Assert.Contains("Done", cut.Find("[data-testid='user-task-actions-done-warning']").TextContent);
        Assert.Empty(cut.FindAll("[data-testid='user-task-actions-problems']"));
    }

    [Fact(DisplayName = "Stored invalid keys show the problems alert")]
    public void StoredProblems_AreListed()
    {
        var cut = RenderEditor("""[{"key":"Timeout"},{"key":""}]""");

        var text = cut.Find("[data-testid='user-task-actions-problems']").TextContent;
        Assert.Contains("reserved", text);
        Assert.Contains("empty key", text);
    }

    [Fact(DisplayName = "Read only disables every control and writes nothing")]
    public void ReadOnly_DisablesEverything()
    {
        var cut = RenderEditor(Stored, readOnly: true);

        Assert.True(cut.Find("[data-testid='user-task-actions-add']").HasAttribute("disabled"));
        Assert.All(cut.FindAll("tbody button"), x => Assert.True(x.HasAttribute("disabled")));
        Assert.Empty(_writes);
    }

    [Fact(DisplayName = "A stored value that is not a list shows the alert, hides the table and writes nothing")]
    public void Unreadable_ShowsTheAlert()
    {
        var cut = RenderEditor("not json");

        Assert.NotNull(cut.Find("[data-testid='user-task-actions-unreadable']"));
        Assert.Empty(cut.FindAll("table"));
        Assert.Empty(_writes);
    }

    [Fact(DisplayName = "Read only and unreadable: the Replace button is disabled")]
    public void ReadOnlyUnreadable_DisablesReplace()
    {
        var cut = RenderEditor("not json", readOnly: true);

        Assert.True(cut.Find("[data-testid='user-task-actions-replace']").HasAttribute("disabled"));
        Assert.Empty(_writes);
    }

    [Fact(DisplayName = "A non-Literal expression is unreadable too")]
    public void ObjectSyntax_IsUnreadable()
    {
        var cut = RenderEditor(new Expression { Type = "Object", Value = "{}" });

        Assert.NotNull(cut.Find("[data-testid='user-task-actions-unreadable']"));
        Assert.Empty(_writes);
    }

    [Fact(DisplayName = "Replace with an empty list writes [] and shows the editor")]
    public void Replace_WritesAnEmptyList()
    {
        var cut = RenderEditor("not json");

        cut.Find("[data-testid='user-task-actions-replace']").Click();

        cut.WaitForAssertion(() => Assert.Single(_writes));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("[]"), AsJson(_writes[0])));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='user-task-actions-unreadable']")));
    }

    // The value arrives as a JsonElement string, as the server returns it.
    private IRenderedComponent<UserTaskActionsEditor> RenderEditor(string stored, bool readOnly = false) =>
        RenderEditor(new Expression { Type = "Literal", Value = JsonDocument.Parse(JsonSerializer.Serialize(stored)).RootElement.Clone() }, readOnly);

    private IRenderedComponent<UserTaskActionsEditor> RenderEditor(Expression expression, bool readOnly = false)
    {
        var context = NewContext(expression, readOnly);
        return Render<UserTaskActionsEditor>(parameters => parameters.Add(x => x.EditorContext, context));
    }

    private DisplayInputEditorContext NewContext(Expression expression, bool readOnly = false) => new()
    {
        InputDescriptor = new InputDescriptor { Name = "ActionDefinitions", DisplayName = "Actions", IsWrapped = true },
        Value = new WrappedInput { Expression = expression },
        IsReadOnly = readOnly,
        OnValueChanged = value =>
        {
            _writes.Add((WrappedInput)value!);
            return Task.CompletedTask;
        }
    };

    private static Expression Literal(string json) => new() { Type = "Literal", Value = JsonDocument.Parse(JsonSerializer.Serialize(json)).RootElement.Clone() };

    private static JsonNode? AsJson(WrappedInput input) => JsonNode.Parse(((JsonArray)input.Expression.Value!).ToJsonString());

    // MudTable's edit button is the first button of the row.
    private static void StartEditing(IRenderedComponent<UserTaskActionsEditor> cut, int row) =>
        cut.FindAll("tbody tr")[row].QuerySelector("button")!.Click();

    private static void StartNewRow(IRenderedComponent<UserTaskActionsEditor> cut, string key)
    {
        cut.Find("[data-testid='user-task-actions-add']").Click();
        cut.WaitForAssertion(() => Assert.Equal(1, RowsInEditMode(cut)));
        cut.FindAll("tbody input")[0].Change(key);
    }

    private static int RowsInEditMode(IRenderedComponent<UserTaskActionsEditor> cut) =>
        cut.FindAll("tbody tr").Count(x => x.QuerySelector("input") != null);

    // In edit mode the apply button is the first button of the row.
    private static void Commit(IRenderedComponent<UserTaskActionsEditor> cut) =>
        cut.Find("tbody tr:has(input) button").Click();

    /// <summary>Stands in for the real ExpressionInput, which needs Monaco and a browser, and shows only its content.</summary>
    private sealed class ExpressionInputStandIn : ComponentBase
    {
        [Parameter] public DisplayInputEditorContext EditorContext { get; set; } = null!;
        [Parameter] public RenderFragment ChildContent { get; set; } = null!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            // The real input replaces its content with the code editor for a script syntax.
            if ((EditorContext.Value as WrappedInput)?.Expression?.Type != "JavaScript")
                builder.AddContent(0, ChildContent);
        }
    }
}
