using Elsa.Studio.Authorization;
using Elsa.Studio.Contracts;
using Elsa.Studio.Extensions;
using Elsa.Studio.Labels.Client;
using Elsa.Studio.Labels.Models;
using Elsa.Studio.Labels.UI.Components;
using Elsa.Studio.Localization;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Components;
using MudBlazor;

using LabelModel = Elsa.Studio.Labels.Models.Label;

namespace Elsa.Studio.Labels.UI.Pages;

/// <summary>
/// Represents the Labels page, which provides functionality for managing labels.
/// </summary>
[UsedImplicitly]
public partial class Labels
{
    private MudTable<LabelModel> _table = null!;
    private HashSet<LabelModel> _selectedRows = new();
    private int? _selectionPage;
    private int? _selectionPageSize;
    private int _loadedItemCount;

    /// <summary>
    /// Gets or sets the dialog service for displaying dialogs.
    /// </summary>
    [Inject] private IDialogService DialogService { get; set; } = default!;

    /// <summary>
    /// Gets or sets the snackbar service for displaying notifications.
    /// </summary>
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    /// <summary>
    /// Gets or sets the navigation manager for handling navigation.
    /// </summary>
    [Inject] NavigationManager NavigationManager { get; set; } = default!;

    /// <summary>
    /// Gets or sets the API client provider for accessing backend APIs.
    /// </summary>
    [Inject] private IBackendApiClientProvider ApiClientProvider { get; set; } = default!;

    [CascadingParameter] private UserPermissions Permissions { get; set; } = UserPermissions.Unknown;

    private bool CanCreate => Permissions.Has(LabelPermissions.Labels, PermissionVerbs.Create);
    private bool CanDelete => Permissions.Has(LabelPermissions.Labels, PermissionVerbs.Delete);

    /// <summary>
    /// Retrieves the labels API client.
    /// </summary>
    /// <returns>An instance of <see cref="ILabelsApi"/>.</returns>
    private async Task<ILabelsApi> GetApiAsync()
    {
        return await ApiClientProvider.GetApiAsync<ILabelsApi>();
    }

    private async Task<ILabelsQueryApi> GetQueryApiAsync()
    {
        return await ApiClientProvider.GetApiAsync<ILabelsQueryApi>();
    }

    /// <summary>
    /// Reloads the table data from the server.
    /// </summary>
    /// <param name="state">The table state.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The table data.</returns>
    private async Task<TableData<LabelModel>> ServerReload(TableState state, CancellationToken cancellationToken)
    {
        var pageSize = state.PageSize > 0 ? state.PageSize : 10;
        if (_selectionPage is not null && (_selectionPage != state.Page || _selectionPageSize != pageSize))
        {
            _selectedRows.Clear();
        }

        _selectionPage = state.Page;
        _selectionPageSize = pageSize;

        var apiClient = await GetQueryApiAsync();
        var labels = await apiClient.ListAsync(state.Page, pageSize, cancellationToken);
        _loadedItemCount = labels.Items.Count;

        return new TableData<LabelModel>
        {
            TotalItems = (int)labels.TotalCount,
            Items = labels.Items
        };
    }

    /// <summary>
    /// Handles the creation of a new label.
    /// </summary>
    private async Task OnCreateClicked()
    {
        var apiClient = await GetApiAsync();
        var parameters = new DialogParameters<CreateLabelDialog>
        {
            { x => x.LabelName, "LabelName" }
        };

        var options = new DialogOptions
        {
            CloseOnEscapeKey = true,
            Position = DialogPosition.Center,
            CloseButton = true,
            FullWidth = true,
            MaxWidth = MaxWidth.Small
        };

        var dialogInstance = await DialogService.ShowAsync<CreateLabelDialog>("New Label", parameters, options);
        var dialogResult = await dialogInstance.Result;
        if (dialogResult is { Canceled: false, Data: LabelInputModel inputModel })
        {
            try
            {
                var model = await apiClient.CreateAsync(inputModel);
                await EditAsync(model.Id);
                Reload();
            }
            catch (Exception e)
            {
                Snackbar.Add(e.ToUserMessage(Localizer), Severity.Error);
            }
        }
    }

    /// <summary>
    /// Navigates to the edit page for the specified label.
    /// </summary>
    /// <param name="id">The ID of the label to edit.</param>
    private async Task EditAsync(string id)
    {
        await InvokeAsync(() => NavigationManager.NavigateTo($"labels/{id}"));
    }

    /// <summary>
    /// Reloads the table data.
    /// </summary>
    private void Reload()
    {
        _table.ReloadServerData();
    }

    /// <summary>
    /// Handles the edit button click for a specific label.
    /// </summary>
    /// <param name="definitionId">The ID of the label to edit.</param>
    private async Task OnEditClicked(string definitionId)
    {
        await EditAsync(definitionId);
    }

    /// <summary>
    /// Handles a row click event in the table.
    /// </summary>
    /// <param name="e">The event arguments.</param>
    private async Task OnRowClick(TableRowClickEventArgs<LabelModel> e)
    {
        await EditAsync(e.Item!.Id);
    }

    /// <summary>
    /// Handles the delete button click for a specific label.
    /// </summary>
    /// <param name="model">The label to delete.</param>
    internal async Task OnDeleteClicked(LabelModel model)
    {
        var result = await DialogService.ShowMessageBoxAsync("Delete label?", "Are you sure you want to delete this label?", yesText: "Delete", cancelText: "Cancel");

        if (result != true)
        {
            return;
        }

        var apiClient = await GetApiAsync();
        try
        {
            await apiClient.DeleteAsync(model.Id);
            _selectedRows.RemoveWhere(x => x.Id == model.Id);
        }
        catch (Exception e)
        {
            Snackbar.Add(e.ToUserMessage(Localizer), Severity.Error);
        }
        finally
        {
            await ReloadAfterDeleteAsync();
        }
    }

    /// <summary>
    /// Handles the bulk delete button click.
    /// </summary>
    private async Task OnBulkDeleteClicked()
    {
        if (_selectedRows.Count == 0)
        {
            return;
        }

        var result = await DialogService.ShowMessageBoxAsync(
            Localizer["Delete selected labels?"],
            Localizer["Are you sure you want to delete the selected labels?"],
            yesText: Localizer["Delete"],
            cancelText: Localizer["Cancel"]);

        if (result != true)
        {
            return;
        }

        var apiClient = await GetApiAsync();

        try
        {
            foreach (var label in _selectedRows.ToList())
            {
                await apiClient.DeleteAsync(label.Id);
                _selectedRows.Remove(label);
            }
        }
        catch (Exception e)
        {
            Snackbar.Add(e.ToUserMessage(Localizer), Severity.Error);
        }
        finally
        {
            await ReloadAfterDeleteAsync();
        }
    }

    /// <summary>
    /// Reloads the table after a delete, rematches the remaining selection by id, and steps back
    /// when the current page is empty.
    /// </summary>
    private async Task ReloadAfterDeleteAsync()
    {
        var remainingIds = _selectedRows.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        await _table.ReloadServerData();
        RematchSelectionToLoadedRows(remainingIds);
        if (_loadedItemCount == 0 && _table.CurrentPage > 0)
        {
            _table.NavigateTo(_table.CurrentPage - 1);
        }
    }

    /// <summary>
    /// <see cref="LabelModel"/> uses reference equality, so a reload replaces the selected instances.
    /// Keep the remaining selection by id against the rows the table just loaded.
    /// </summary>
    private void RematchSelectionToLoadedRows(HashSet<string> remainingIds)
    {
        _selectedRows.Clear();
        foreach (var row in _table.FilteredItems)
        {
            if (remainingIds.Contains(row.Id))
            {
                _selectedRows.Add(row);
            }
        }
    }
}
