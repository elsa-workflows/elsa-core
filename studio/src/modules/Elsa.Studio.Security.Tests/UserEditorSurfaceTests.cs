using Bunit;
using Elsa.Studio.Contracts;
using Elsa.Studio.DomInterop.Contracts;
using Elsa.Studio.Security.Client;
using Elsa.Studio.Security.Components;
using Elsa.Studio.Security.Contracts;
using Elsa.Studio.Security.Models;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using MudBlazor;
using Xunit;

namespace Elsa.Studio.Security.Tests;

public sealed class UserEditorSurfaceTests : BunitContext, IAsyncLifetime
{
    public UserEditorSurfaceTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
    }

    [Fact]
    public void CreateSurface_WhenCreateAccessOpensAfterTheFirstLoad_LoadsAssignableRoles()
    {
        var roles = new StubRolesApi
        {
            Roles = [new RoleSummary { Id = "admin-role", Name = "Administrators" }]
        };
        var users = new StubUsersApi();
        Register(users, roles);

        var deniedCreate = new UserAdministrationAccess(
            UserAdministrationAccessState.Ready, CanView: true, CanCreate: false, CanUpdate: false, CanDelete: false);

        var cut = Render<UserEditorSurface>(parameters => parameters.Add(x => x.Access, deniedCreate));
        cut.WaitForAssertion(() => Assert.Contains("cannot create a user", cut.Markup, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, roles.ListCalls);
        Assert.Equal(0, users.ListCalls);
        Assert.DoesNotContain("Create an Elsa account", cut.Markup);

        cut.Render(parameters => parameters.Add(x => x.Access, ReadyAccess));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Create an Elsa account", cut.Markup);
            Assert.DoesNotContain("Role assignment is unavailable", cut.Markup);
            Assert.Equal(1, roles.ListCalls);
        });
        Assert.Equal(0, users.ListCalls);
    }

    [Fact]
    public void CreateSurface_WhenCreateAccessIsToggledAfterASuccessfulLoad_KeepsTheDraftAndDoesNotReload()
    {
        var roles = new StubRolesApi
        {
            Roles = [new RoleSummary { Id = "admin-role", Name = "Administrators" }]
        };
        Register(new StubUsersApi(), roles);

        var cut = Render<UserEditorSurface>(parameters => parameters.Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Create an Elsa account", cut.Markup);
            Assert.Equal(1, roles.ListCalls);
        });
        cut.Find("input[aria-label='Username']").Change("alice");

        var deniedCreate = new UserAdministrationAccess(
            UserAdministrationAccessState.Ready, CanView: true, CanCreate: false, CanUpdate: false, CanDelete: false);
        cut.Render(parameters => parameters.Add(x => x.Access, deniedCreate));
        cut.WaitForAssertion(() => Assert.Contains("cannot create a user", cut.Markup, StringComparison.OrdinalIgnoreCase));

        cut.Render(parameters => parameters.Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Create an Elsa account", cut.Markup);
            Assert.Equal("alice", cut.Find("input[aria-label='Username']").GetAttribute("value"));
        });
        Assert.Equal(1, roles.ListCalls);
    }

    [Fact]
    public void EditSurface_WhenMutationsAreStrippedDuringARefresh_StillLoadsTheUser()
    {
        var users = new StubUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "alice", Roles = ["admin-role"] }]
        };
        var roles = new StubRolesApi
        {
            Roles = [new RoleSummary { Id = "admin-role", Name = "Administrators" }]
        };
        Register(users, roles);

        var mutationStripped = new UserAdministrationAccess(
            UserAdministrationAccessState.Ready, CanView: true, CanCreate: false, CanUpdate: false, CanDelete: false);

        var cut = Render<UserEditorSurface>(parameters => parameters
            .Add(x => x.Id, "user-1")
            .Add(x => x.Access, mutationStripped));

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("input[aria-label='Username'][value='alice']")));
        Assert.Equal(1, users.ListCalls);
        Assert.Equal(1, roles.ListCalls);
    }

    private void Register(IUsersApi users, IRolesApi roles)
    {
        Services.AddSingleton<IBackendApiClientProvider>(new StubBackendApiClientProvider(users, roles));
        Services.AddSingleton<IRoleAdministrationAccessService>(new StubRoleAccessService(new RoleAdministrationAccess(
            RoleAdministrationAccessState.Ready, CanView: true, CanCreate: false, CanUpdate: false, CanDelete: false)));
        Services.AddSingleton<IClipboard>(new StubClipboard());
        Render<MudPopoverProvider>();
    }

    private static UserAdministrationAccess ReadyAccess =>
        new(UserAdministrationAccessState.Ready, CanView: true, CanCreate: true, CanUpdate: true, CanDelete: false);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await base.DisposeAsync();

    private sealed class StubBackendApiClientProvider(IUsersApi users, IRolesApi roles) : IBackendApiClientProvider
    {
        public Uri Url { get; } = new("https://localhost/");

        public ValueTask<T> GetApiAsync<T>(CancellationToken cancellationToken = default) where T : class =>
            ValueTask.FromResult(typeof(T) == typeof(IUsersApi) ? (T)(object)users : (T)(object)roles);
    }

    private sealed class StubRoleAccessService(RoleAdministrationAccess access) : IRoleAdministrationAccessService
    {
        public Task<RoleAdministrationAccess> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(access);
        public void Invalidate()
        {
        }
    }

    private sealed class StubClipboard : IClipboard
    {
        public Task CopyText(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubUsersApi : IUsersApi
    {
        public ICollection<UserSummary> Users { get; set; } = [];
        public int ListCalls { get; private set; }

        public Task<ListUsersResponse> ListAsync(CancellationToken cancellationToken = default)
        {
            ListCalls++;
            return Task.FromResult(new ListUsersResponse { Users = Users });
        }

        public Task<CreateUserResponse> CreateAsync(CreateUserRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<UserSummary> UpdateAsync(string id, UpdateUserRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubRolesApi : IRolesApi
    {
        public ICollection<RoleSummary> Roles { get; set; } = [];
        public int ListCalls { get; private set; }

        public Task<ListRolesResponse> ListAsync(CancellationToken cancellationToken = default)
        {
            ListCalls++;
            return Task.FromResult(new ListRolesResponse { Roles = Roles });
        }

        public Task<CreateRoleResponse> CreateAsync(CreateRoleRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<UpdateRoleResponse> UpdateAsync(string id, UpdateRoleRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<RoleDeletionImpactResponse> GetDeletionImpactAsync(string id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task RemediateAndDeleteAsync(string id, RoleRemediationRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
