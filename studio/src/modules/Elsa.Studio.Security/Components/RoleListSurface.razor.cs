using Elsa.Studio.Contracts;
using Elsa.Studio.Security.Client;
using Elsa.Studio.Security.Models;
using Elsa.Studio.Security.Services;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Elsa.Studio.Security.Components;

/// <summary>
/// Lists the roles visible in the current tenant. Rendered only after
/// <see cref="RoleAdministrationAccessBoundary"/> established that the caller may view roles.
/// </summary>
public partial class RoleListSurface : IAsyncDisposable
{
    private readonly CancellationTokenSource _loadCancellation = new();
    private IReadOnlyList<RoleSummary> _roles = [];
    private string _search = string.Empty;
    private IdentityApiErrorInfo? _loadError;
    private bool _isLoading = true;
    private bool _navigationStarted;
    private bool _deleteDialogOpen;
    private bool _disposed;

    [Parameter, EditorRequired] public RoleAdministrationAccess Access { get; set; } = RoleAdministrationAccess.Unavailable;
    [Inject] private IBackendApiClientProvider ApiClientProvider { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private NavigationManager NavigationManager { get; set; } = default!;

    private IReadOnlyList<RoleSummary> FilteredRoles =>
        string.IsNullOrWhiteSpace(_search)
            ? _roles
            : _roles.Where(HasSearchMatch).ToList();

    private string ResultSummary
    {
        get
        {
            var count = FilteredRoles.Count;
            var label = count == 1 ? "role" : "roles";
            return $"{count} {label}";
        }
    }

    protected override async Task OnInitializedAsync() => await LoadRolesAsync(_loadCancellation.Token);

    private async Task LoadRolesAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        _isLoading = true;
        _loadError = null;
        await InvokeAsync(StateHasChanged);

        try
        {
            var api = await ApiClientProvider.GetApiAsync<IRolesApi>(cancellationToken);
            var response = await api.ListAsync(cancellationToken);
            _roles = response.Roles?.ToList() ?? [];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (!_disposed)
        {
            _loadError = IdentityApiErrorMapper.Describe(exception);
        }
        finally
        {
            if (!_disposed)
            {
                _isLoading = false;
                await InvokeAsync(StateHasChanged);
            }
        }
    }

    private async Task ReloadAsync()
    {
        if (_disposed || _isLoading)
        {
            return;
        }

        await LoadRolesAsync(_loadCancellation.Token);
    }

    private Task OnSearchChanged(string? value)
    {
        _search = value ?? string.Empty;
        return InvokeAsync(StateHasChanged);
    }

    private Task ClearSearch() => OnSearchChanged(string.Empty);

    private void NavigateToCreate()
    {
        if (_navigationStarted || _disposed)
        {
            return;
        }

        _navigationStarted = true;
        NavigationManager.NavigateTo("/security/roles/new");
    }

    private void OnRoleRowClick(TableRowClickEventArgs<RoleSummary> args) => OpenRoleDetails(args.Item);

    private void OpenRoleDetails(RoleSummary? role)
    {
        if (_navigationStarted || _disposed || string.IsNullOrWhiteSpace(role?.Id))
        {
            return;
        }

        _navigationStarted = true;
        NavigationManager.NavigateTo($"/security/roles/{Uri.EscapeDataString(role.Id)}");
    }

    private static string RoleDetailsUrl(RoleSummary role) =>
        $"/security/roles/{Uri.EscapeDataString(role.Id)}";

    private async Task OpenDeleteRoleAsync(RoleSummary role)
    {
        if (_disposed || _deleteDialogOpen || !Access.CanDelete)
        {
            return;
        }

        var cancellationToken = _loadCancellation.Token;
        _deleteDialogOpen = true;
        try
        {
            var result = await DialogService.ShowRoleDeletionAsync(role, Access, _roles);
            if (!_disposed && result?.ShouldRefresh == true)
            {
                await LoadRolesAsync(cancellationToken);
            }
        }
        finally
        {
            _deleteDialogOpen = false;
        }
    }

    private bool HasSearchMatch(RoleSummary role)
    {
        var search = _search.Trim();
        return role.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
               role.Id.Contains(search, StringComparison.OrdinalIgnoreCase) ||
               (role.Permissions?.Any(permission => permission.Contains(search, StringComparison.OrdinalIgnoreCase)) ?? false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _loadCancellation.CancelAsync();
        _loadCancellation.Dispose();
    }
}
