using Elsa.Api.Client.Extensions;
using Elsa.Api.Client.Resources.Scripting.Models;
using Elsa.Api.Client.Shared.Models;
using Elsa.Studio.Models;
using Humanizer;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Elsa.Studio.UserTasks.Components;

/// <summary>
/// Renders an editor for the actions of a user task, stored as a Literal expression holding a JSON array.
/// </summary>
public partial class UserTaskActionsEditor
{
    [Inject] private ISnackbar Snackbar { get; set; } = null!;

    private List<UserTaskActionRow> _rows = [];
    private IReadOnlyList<UserTaskActionProblem> _loadedProblems = [];
    private bool _isUnreadable;
    private bool _loaded;
    private bool _saving;
    private Expression? _lastSeen;
    private UserTaskActionRow? _editing;
    private UserTaskActionRow? _snapshot;
    private bool _editingNewRow;
    private UserTaskActionRow? _pendingEdit;
    private MudTable<UserTaskActionRow>? _table;

    /// <summary>
    /// Gets or sets the editor context.
    /// </summary>
    [Parameter]
    public DisplayInputEditorContext EditorContext { get; set; } = null!;

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        // The parent renders again after every update, so the value is read again only when it is another
        // expression than the one read or written last, and never while a row is being edited.
        var expression = (EditorContext.Value as WrappedInput)?.Expression;

        // Another syntax (a script) replaces the table, so an edit in progress is gone with it; read again below.
        if (_editing != null && expression?.Type is { } type && type != "Literal")
        {
            EndEdit();
            _pendingEdit = null;
        }

        if (_editing != null)
            return;

        if (_loaded && ReferenceEquals(expression, _lastSeen))
            return;

        _loaded = true;
        _lastSeen = expression;
        _isUnreadable = !UserTaskActionsJson.TryRead(expression, out var rows);
        _rows = rows;
        _loadedProblems = UserTaskActionsJson.Problems(_rows);
    }

    /// <inheritdoc />
    protected override void OnAfterRender(bool firstRender)
    {
        // MudTable only shows a row that was just added in edit mode after it has rendered the row.
        if (_pendingEdit == null || _table == null)
            return;

        var row = _pendingEdit;
        _pendingEdit = null;
        _table.SetEditingItem(row);
        StateHasChanged();
    }

    private string GetStoredText()
    {
        var expression = (EditorContext.Value as WrappedInput)?.Expression;
        return $"{expression?.Type}: {expression?.Value}";
    }

    private async Task SaveAsync()
    {
        var expression = new Expression { Type = "Literal", Value = UserTaskActionsJson.Write(_rows) };
        _lastSeen = expression;
        _loadedProblems = UserTaskActionsJson.Problems(_rows);
        await EditorContext.UpdateExpressionAsync(expression);
    }

    // Saves after an in-memory change; when the save fails, undo puts the rows back, and the context, the expression and the
    // activity JSON get what they had (InputsTab writes the activity before it notifies, and the notification can fail).
    // Nothing may escape an event handler: it would end the circuit.
    private async Task TrySaveAsync(Action undo)
    {
        var previousValue = EditorContext.Value;
        var previous = (previousValue as WrappedInput)?.Expression;
        var activity = EditorContext.Activity;
        var propName = EditorContext.InputDescriptor.Name.Camelize();
        var previousProperty = activity?.GetProperty(propName)?.DeepClone();

        _saving = true;

        try
        {
            await SaveAsync();
        }
        catch (Exception)
        {
            undo();

            EditorContext.Value = previousValue;

            if (previousValue is WrappedInput wrapped && previous != null)
                wrapped.Expression = previous;

            // Removes the property when there was none.
            if (previousProperty != null)
                activity![propName] = previousProperty;
            else
                activity?.Remove(propName);

            _lastSeen = previous;
            _loadedProblems = UserTaskActionsJson.Problems(_rows);

            // No technical detail on screen.
            Snackbar.Add(Localizer["The action could not be saved. Try again."], Severity.Error);
        }
        finally
        {
            _saving = false;
        }
    }

    private void OnRowEditPreview(object data)
    {
        var row = (UserTaskActionRow)data;

        // The row added by the editor is already being edited.
        if (ReferenceEquals(_editing, row))
            return;

        _editing = row;
        _editingNewRow = false;
        _snapshot = new UserTaskActionRow { Key = row.Key, Label = row.Label, Source = row.Source };
        StateHasChanged();
    }

    private void OnRowEditCancel(object data)
    {
        Revert((UserTaskActionRow)data);
        StateHasChanged();
    }

    // MudTable takes an Action here, as in Dictionary. Nothing may escape an async void: it would end the circuit.
    private async void OnRowEditCommit(object data)
    {
        try
        {
            if (_saving)
                return;

            var row = (UserTaskActionRow)data;
            row.Key = row.Key.Trim();
            row.Label = row.Label.Trim();

            var index = _rows.IndexOf(row);

            // The list as it was before the edit: the row as snapshotted, or without the new row.
            var before = _editingNewRow
                ? _rows.Where(x => !ReferenceEquals(x, row)).ToList()
                : _rows.Select(x => ReferenceEquals(x, row) ? _snapshot! : x).ToList();

            if (!UserTaskActionsJson.CanCommit(before, _rows, index))
            {
                Snackbar.Add(Localizer["The action was not saved: its key must not be empty, repeated or reserved (Timeout, Cancelled)."], Severity.Error);
                Revert(row);
                StateHasChanged();
                return;
            }

            var snapshot = _snapshot;
            var isNewRow = _editingNewRow;
            EndEdit();

            // A failed save puts the row back as it was, or drops it when it was new.
            await TrySaveAsync(() =>
            {
                if (isNewRow)
                {
                    _rows.Remove(row);
                }
                else if (snapshot != null)
                {
                    row.Key = snapshot.Key;
                    row.Label = snapshot.Label;
                }
            });

            StateHasChanged();
        }
        catch (Exception)
        {
            // No technical detail on screen.
            Snackbar.Add(Localizer["The action could not be saved. Try again."], Severity.Error);
            StateHasChanged();
        }
    }

    // Puts the edited row back as it was, or drops a row that was never saved.
    private void Revert(UserTaskActionRow row)
    {
        if (_editingNewRow)
        {
            _rows.Remove(row);
        }
        else if (_snapshot != null)
        {
            row.Key = _snapshot.Key;
            row.Label = _snapshot.Label;
        }

        EndEdit();
    }

    private void EndEdit()
    {
        _editing = null;
        _snapshot = null;
        _editingNewRow = false;
    }

    private void OnAddClicked()
    {
        var row = new UserTaskActionRow { Key = GetFreeKey() };
        _rows.Add(row);
        _editing = row;
        _editingNewRow = true;
        _snapshot = null;
        _pendingEdit = row;
    }

    // The first Action{n} that is not used yet; Count + 1 would collide after a removal.
    private string GetFreeKey()
    {
        var used = _rows.Select(x => x.Key.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var n = 1;

        while (used.Contains($"Action{n}"))
            n++;

        return $"Action{n}";
    }

    private async Task OnRemoveAsync(UserTaskActionRow row)
    {
        var index = _rows.IndexOf(row);

        if (_saving || index < 0)
            return;

        _rows.RemoveAt(index);
        await TrySaveAsync(() => _rows.Insert(index, row));
    }

    private async Task OnMoveAsync(UserTaskActionRow row, int offset)
    {
        var index = _rows.IndexOf(row);
        var target = index + offset;

        if (_saving || index < 0 || target < 0 || target >= _rows.Count)
            return;

        (_rows[index], _rows[target]) = (_rows[target], _rows[index]);
        await TrySaveAsync(() => (_rows[index], _rows[target]) = (_rows[target], _rows[index]));
    }

    private async Task OnReplaceClickedAsync()
    {
        if (_saving)
            return;

        var rows = _rows;
        _rows = [];
        _isUnreadable = false;
        await TrySaveAsync(() =>
        {
            _rows = rows;
            _isUnreadable = true;
        });
    }

    private string DescribeProblem(UserTaskActionProblem problem) => problem.Kind switch
    {
        UserTaskActionProblemKind.EmptyKey => Localizer["An action has an empty key."],
        UserTaskActionProblemKind.DuplicateKey => Localizer["The action key \"{0}\" is used more than once (case is ignored).", problem.Key],
        _ => Localizer["The action key \"{0}\" is reserved.", problem.Key]
    };
}
