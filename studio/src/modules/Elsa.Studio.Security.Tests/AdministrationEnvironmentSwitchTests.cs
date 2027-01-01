using Bunit;
using Elsa.Studio.Contracts;
using Elsa.Studio.DomInterop.Contracts;
using Elsa.Studio.Security.Client;
using Elsa.Studio.Security.Components;
using Elsa.Studio.Security.Contracts;
using Elsa.Studio.Security.Models;
using Elsa.Studio.Security.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Xunit;

namespace Elsa.Studio.Security.Tests;

public sealed class AdministrationEnvironmentSwitchTests : BunitContext, IAsyncLifetime
{
    private static readonly Uri BackendA = new("https://a.example/");
    private static readonly Uri BackendB = new("https://b.example/");

    private static readonly UserAdministrationAccess ReadyUsers =
        new(UserAdministrationAccessState.Ready, CanView: true, CanCreate: true, CanUpdate: true, CanDelete: true);

    private static readonly RoleAdministrationAccess ReadyRoles =
        new(RoleAdministrationAccessState.Ready, CanView: true, CanCreate: true, CanUpdate: true, CanDelete: true);

    public AdministrationEnvironmentSwitchTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
    }

    [Fact]
    public void UserList_AfterEnvironmentSwitch_ReloadsFromTheNewBackendAndDropsOldRecords()
    {
        // Arrange
        var usersA = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-a", Name = "Alice-A" }]
        };
        var usersB = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-b", Name = "Bob-B" }]
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, usersA);
        backend.Map(BackendB, usersB);
        var cache = new TestPermissionSnapshotCache();
        RegisterUserServices(new TestUserAccessService(ReadyUsers), backend, cache);

        var cut = Render<UserAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, UserList));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Alice-A", cut.Markup);
            Assert.DoesNotContain("Bob-B", cut.Markup);
        });
        Assert.Equal(1, usersA.ListCalls);
        Assert.Equal(0, usersB.ListCalls);

        // Act
        backend.Url = BackendB;
        cache.Invalidate();

        // Assert
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Bob-B", cut.Markup);
            Assert.DoesNotContain("Alice-A", cut.Markup);
            Assert.DoesNotContain("user-a", cut.Markup);
        });
        Assert.Equal(1, usersA.ListCalls);
        Assert.Equal(1, usersB.ListCalls);
    }

    [Fact]
    public void UserEditor_AfterEnvironmentSwitch_ReloadsFromTheNewBackendAndDropsOldRecords()
    {
        // Arrange
        var usersA = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "Alice-A" }]
        };
        var usersB = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "Bob-B" }]
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, usersA, EmptyRoles());
        backend.Map(BackendB, usersB, EmptyRoles());
        var cache = new TestPermissionSnapshotCache();
        RegisterUserServices(new TestUserAccessService(ReadyUsers), backend, cache);

        var cut = Render<UserAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, UserEditor("user-1")));

        cut.WaitForAssertion(() => Assert.Contains("Alice-A", cut.Markup));
        Assert.DoesNotContain("Bob-B", cut.Markup);
        Assert.Equal(1, usersA.ListCalls);
        Assert.Equal(0, usersB.ListCalls);

        // Act
        backend.Url = BackendB;
        cache.Invalidate();

        // Assert
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Bob-B", cut.Markup);
            Assert.DoesNotContain("Alice-A", cut.Markup);
        });
        Assert.Equal(1, usersA.ListCalls);
        Assert.Equal(1, usersB.ListCalls);
    }

    [Fact]
    public void RoleEditor_AfterEnvironmentSwitch_ReloadsFromTheNewBackendAndDropsOldRecords()
    {
        // Arrange
        var rolesA = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "auditors", Name = "Auditors-A" }]
        };
        var rolesB = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "auditors", Name = "Auditors-B" }]
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, rolesA, EmptyPermissions());
        backend.Map(BackendB, rolesB, EmptyPermissions());
        var cache = new TestPermissionSnapshotCache();
        RegisterRoleServices(new TestRoleAccessService(ReadyRoles), backend, cache);

        var cut = Render<RoleAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, RoleEditor("auditors")));

        cut.WaitForAssertion(() => Assert.Contains("Auditors-A", cut.Markup));
        Assert.DoesNotContain("Auditors-B", cut.Markup);
        Assert.Equal(1, rolesA.ListCalls);
        Assert.Equal(0, rolesB.ListCalls);

        // Act
        backend.Url = BackendB;
        cache.Invalidate();

        // Assert
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Auditors-B", cut.Markup);
            Assert.DoesNotContain("Auditors-A", cut.Markup);
        });
        Assert.Equal(1, rolesA.ListCalls);
        Assert.Equal(1, rolesB.ListCalls);
    }

    [Fact]
    public void RoleList_AfterEnvironmentSwitch_ReloadsFromTheNewBackendAndDropsOldRecords()
    {
        // Arrange
        var rolesA = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "role-a", Name = "Auditors-A" }]
        };
        var rolesB = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "role-b", Name = "Operators-B" }]
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, rolesA);
        backend.Map(BackendB, rolesB);
        var cache = new TestPermissionSnapshotCache();
        RegisterRoleServices(new TestRoleAccessService(ReadyRoles), backend, cache);

        var cut = Render<RoleAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, RoleList));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Auditors-A", cut.Markup);
            Assert.DoesNotContain("Operators-B", cut.Markup);
        });
        Assert.Equal(1, rolesA.ListCalls);
        Assert.Equal(0, rolesB.ListCalls);

        // Act
        backend.Url = BackendB;
        cache.Invalidate();

        // Assert
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Operators-B", cut.Markup);
            Assert.DoesNotContain("Auditors-A", cut.Markup);
            Assert.DoesNotContain("role-a", cut.Markup);
        });
        Assert.Equal(1, rolesA.ListCalls);
        Assert.Equal(1, rolesB.ListCalls);
    }

    [Fact]
    public void UserEditor_WhenPermissionIsRecheckedOnTheSameBackend_KeepsTheUnsavedDraft()
    {
        // Arrange
        var users = new RecordingUsersApi();
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, users, EmptyRoles());
        var cache = new TestPermissionSnapshotCache();
        RegisterUserServices(new TestUserAccessService(ReadyUsers), backend, cache);

        var cut = Render<UserAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, UserEditor(id: null)));

        cut.WaitForAssertion(() => Assert.Contains("Create an Elsa account", cut.Markup));
        cut.Find("input[aria-label='Username']").Change("draft-from-a");
        Assert.Equal("draft-from-a", cut.Find("input[aria-label='Username']").GetAttribute("value"));
        Assert.Equal(0, users.ListCalls);

        // Act
        cache.Invalidate();

        // Assert
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Create an Elsa account", cut.Markup);
            Assert.Equal("draft-from-a", cut.Find("input[aria-label='Username']").GetAttribute("value"));
        });
        Assert.Equal(0, users.ListCalls);
        Assert.Equal(0, users.CreateCalls);
    }

    [Fact]
    public void RoleEditor_WhenPermissionIsRecheckedOnTheSameBackend_KeepsTheUnsavedDraft()
    {
        // Arrange
        var roles = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "auditors", Name = "Auditors-A" }]
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, roles, EmptyPermissions());
        var cache = new TestPermissionSnapshotCache();
        RegisterRoleServices(new TestRoleAccessService(ReadyRoles), backend, cache);

        var cut = Render<RoleAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, RoleEditor("auditors")));

        cut.WaitForAssertion(() => Assert.Equal("Auditors-A", cut.Find("input[aria-label='Role name']").GetAttribute("value")));
        cut.Find("input[aria-label='Role name']").Input("Draft From A");
        Assert.Equal("Draft From A", cut.Find("input[aria-label='Role name']").GetAttribute("value"));

        // Act
        cache.Invalidate();

        // Assert
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Draft From A", cut.Find("input[aria-label='Role name']").GetAttribute("value"));
            Assert.DoesNotContain("Checking access", cut.Markup);
        });
        Assert.Equal(1, roles.ListCalls);
        Assert.Equal(0, roles.UpdateCalls);
    }

    [Fact]
    public async Task UserEditor_SaveAfterEnvironmentSwitch_DoesNotSendThePreviousDraftToTheNewBackend()
    {
        // Arrange
        var usersA = new RecordingUsersApi();
        var usersB = new RecordingUsersApi
        {
            Created = new CreateUserResponse { Id = "user-b", Name = "from-b" }
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, usersA, EmptyRoles());
        backend.Map(BackendB, usersB, EmptyRoles());
        var access = new ControllableUserAccessService(ReadyUsers);
        var cache = new TestPermissionSnapshotCache();
        RegisterUserServices(access, backend, cache);

        var cut = Render<UserAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, UserEditor(id: null)));

        cut.WaitForAssertion(() => Assert.Contains("Create an Elsa account", cut.Markup));
        cut.Find("input[aria-label='Username']").Change("from-a");
        Assert.Equal("from-a", cut.Find("input[aria-label='Username']").GetAttribute("value"));

        // Act: switch while the access re-check is in flight.
        access.Block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Url = BackendB;
        cache.Invalidate();
        await access.WaitForCallAsync(2);

        // Assert: mutations stay disabled, so the previous draft cannot be saved to B.
        Assert.DoesNotContain("Create an Elsa account", cut.Markup);
        Assert.Contains("cannot create a user", cut.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, usersA.CreateCalls);
        Assert.Equal(0, usersB.CreateCalls);

        // Act: finish the re-check so the create surface remounts against B.
        access.Block.SetResult();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Create an Elsa account", cut.Markup);
            Assert.DoesNotContain("from-a", cut.Markup);
        });

        cut.Find("input[aria-label='Username']").Change("from-b");
        cut.FindAll("button").Single(button => button.TextContent.Contains("Create user", StringComparison.Ordinal)).Click();

        // Assert
        cut.WaitForAssertion(() => Assert.Equal(1, usersB.CreateCalls));
        Assert.Equal("from-b", usersB.LastCreate!.Name);
        Assert.Equal(0, usersA.CreateCalls);
        Assert.NotEqual("from-a", usersB.LastCreate.Name);
    }

    [Fact]
    public async Task RoleEditor_SaveAfterEnvironmentSwitch_DoesNotSendThePreviousDraftToTheNewBackend()
    {
        // Arrange
        var rolesA = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "auditors", Name = "Auditors-A" }]
        };
        var rolesB = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "auditors", Name = "Auditors-B" }],
            Updated = new UpdateRoleResponse { Id = "auditors", Name = "Auditors-B" }
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, rolesA, EmptyPermissions());
        backend.Map(BackendB, rolesB, EmptyPermissions());
        var access = new ControllableRoleAccessService(ReadyRoles);
        var cache = new TestPermissionSnapshotCache();
        RegisterRoleServices(access, backend, cache);

        var cut = Render<RoleAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, RoleEditor("auditors")));

        cut.WaitForAssertion(() => Assert.Equal("Auditors-A", cut.Find("input[aria-label='Role name']").GetAttribute("value")));
        cut.Find("input[aria-label='Role name']").Input("Draft From A");
        Assert.Equal("Draft From A", cut.Find("input[aria-label='Role name']").GetAttribute("value"));

        // Act: switch while the access re-check is in flight.
        access.Block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Url = BackendB;
        cache.Invalidate();
        await access.WaitForCallAsync(2);

        // Assert: the edit surface stays mounted on A's draft, but Save is stripped.
        Assert.Equal("Draft From A", cut.Find("input[aria-label='Role name']").GetAttribute("value"));
        Assert.DoesNotContain(cut.FindAll("button"), button => button.TextContent.Contains("Save changes", StringComparison.Ordinal));
        Assert.Equal(0, rolesA.UpdateCalls);
        Assert.Equal(0, rolesB.UpdateCalls);

        // Act: finish the re-check so the editor remounts against B, then Save.
        access.Block.SetResult();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Auditors-B", cut.Find("input[aria-label='Role name']").GetAttribute("value"));
            Assert.DoesNotContain("Draft From A", cut.Markup);
        });

        cut.FindAll("button").Single(button => button.TextContent.Contains("Save changes", StringComparison.Ordinal)).Click();

        // Assert
        cut.WaitForAssertion(() => Assert.Equal(1, rolesB.UpdateCalls));
        Assert.Equal("Auditors-B", rolesB.LastUpdate!.Name);
        Assert.Equal(0, rolesA.UpdateCalls);
        Assert.NotEqual("Draft From A", rolesB.LastUpdate.Name);
    }

    [Fact]
    public async Task RoleEditor_SaveWithPendingAdvancedGrantEdit_DoesNotWriteAfterAnEnvironmentSwitchDuringTheAwait()
    {
        // Arrange
        var rolesA = new RecordingRolesApi
        {
            Roles =
            [
                new RoleSummary
                {
                    Id = "auditors",
                    Name = "Auditors-A",
                    Permissions = ["workflows/*:view"]
                }
            ]
        };
        var rolesB = new RecordingRolesApi
        {
            Roles =
            [
                new RoleSummary
                {
                    Id = "auditors",
                    Name = "Auditors-B",
                    Permissions = ["workflows/*:view"]
                }
            ]
        };
        var permissionsA = new RecordingPermissionsApi();
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, rolesA, permissionsA);
        backend.Map(BackendB, rolesB, EmptyPermissions());
        var access = new ControllableRoleAccessService(ReadyRoles);
        var cache = new TestPermissionSnapshotCache();
        RegisterRoleServices(access, backend, cache);

        var cut = Render<RoleAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, RoleEditor("auditors")));

        cut.WaitForAssertion(() => Assert.Equal("Auditors-A", cut.Find("input[aria-label='Role name']").GetAttribute("value")));
        cut.FindAll("[role='tab']").Single(tab => tab.TextContent.Contains("Advanced grants", StringComparison.OrdinalIgnoreCase)).Click();
        cut.Find("button[aria-label='Edit advanced grant workflows/*:view']").Click();
        cut.Find("input[aria-label='Edit advanced grant workflows/*:view']").Input("secrets/*:view");
        Assert.Equal(1, permissionsA.ReachCalls);

        permissionsA.ReachBlock = new TaskCompletionSource<PermissionReachResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Act: start Save so the pending grant edit awaits reach, then switch while that call is pending.
        var save = cut.FindAll("button").Single(button => button.TextContent.Contains("Save changes", StringComparison.Ordinal)).ClickAsync();
        cut.WaitForAssertion(() => Assert.Equal(2, permissionsA.ReachCalls));

        access.Block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Url = BackendB;
        cache.Invalidate();
        await access.WaitForCallAsync(2);

        permissionsA.ReachBlock.SetResult(new PermissionReachResponse { Resource = "secrets", Count = 0 });
        await save;

        // Assert
        Assert.Equal(0, rolesA.UpdateCalls);
        Assert.Equal(0, rolesB.UpdateCalls);
    }

    [Fact]
    public async Task UserEditor_DeleteAfterEnvironmentSwitchDuringConfirm_DoesNotDeleteOnEitherBackend()
    {
        // Arrange
        var usersA = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "Alice-A" }]
        };
        var usersB = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "Bob-B" }]
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, usersA, EmptyRoles());
        backend.Map(BackendB, usersB, EmptyRoles());
        var access = new ControllableUserAccessService(ReadyUsers);
        var cache = new TestPermissionSnapshotCache();
        RegisterUserServices(access, backend, cache);
        var dialogs = Render<MudDialogProvider>();

        var cut = Render<UserAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, UserEditor("user-1")));

        cut.WaitForAssertion(() => Assert.Contains("Alice-A", cut.Markup));
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Delete user").Click();
        dialogs.WaitForAssertion(() => Assert.Contains("Delete Alice-A?", dialogs.Markup));

        // Act: switch between the confirm dialog and the delete.
        access.Block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Url = BackendB;
        cache.Invalidate();
        await access.WaitForCallAsync(2);

        await dialogs.InvokeAsync(() =>
            dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Delete").Click());

        // Assert
        Assert.Equal(0, usersA.DeleteCalls);
        Assert.Equal(0, usersB.DeleteCalls);
    }

    [Fact]
    public async Task UserList_DeleteAfterEnvironmentSwitchDuringConfirm_DoesNotDeleteOnEitherBackend()
    {
        // Arrange
        var usersA = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "Alice-A" }]
        };
        var usersB = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "Bob-B" }]
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, usersA, EmptyRoles());
        backend.Map(BackendB, usersB, EmptyRoles());
        var access = new ControllableUserAccessService(ReadyUsers);
        var cache = new TestPermissionSnapshotCache();
        RegisterUserServices(access, backend, cache);
        var dialogs = Render<MudDialogProvider>();

        var cut = Render<UserAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, UserList));

        cut.WaitForAssertion(() => Assert.Contains("Alice-A", cut.Markup));
        cut.Find("button[aria-label='Delete user Alice-A']").Click();
        dialogs.WaitForAssertion(() => Assert.Contains("Delete Alice-A?", dialogs.Markup));

        // Act: switch between the confirm dialog and the delete.
        access.Block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Url = BackendB;
        cache.Invalidate();
        await access.WaitForCallAsync(2);

        await dialogs.InvokeAsync(() =>
            dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Delete").Click());

        // Assert
        Assert.Equal(0, usersA.DeleteCalls);
        Assert.Equal(0, usersB.DeleteCalls);
    }

    [Fact]
    public async Task UserList_DeleteAfterEnvironmentSwitchRemountsThenConfirm_DoesNotThrowOrDeleteOnEitherBackend()
    {
        // Arrange
        var usersA = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "Alice-A" }]
        };
        var usersB = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "Bob-B" }]
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, usersA, EmptyRoles());
        backend.Map(BackendB, usersB, EmptyRoles());
        var access = new ControllableUserAccessService(ReadyUsers);
        var cache = new TestPermissionSnapshotCache();
        RegisterUserServices(access, backend, cache);
        var dialogs = Render<MudDialogProvider>();

        var cut = Render<UserAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, UserList));

        cut.WaitForAssertion(() => Assert.Contains("Alice-A", cut.Markup));
        cut.Find("button[aria-label='Delete user Alice-A']").Click();
        dialogs.WaitForAssertion(() => Assert.Contains("Delete Alice-A?", dialogs.Markup));

        // Act: let the new backend remount the list, then confirm the original dialog.
        access.Block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Url = BackendB;
        cache.Invalidate();
        await access.WaitForCallAsync(2);
        access.Block.SetResult();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Bob-B", cut.Markup);
            Assert.DoesNotContain("Alice-A", cut.Markup);
        });

        var exception = await Record.ExceptionAsync(async () =>
        {
            await dialogs.InvokeAsync(() =>
                dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Delete").Click());
        });

        // Assert
        Assert.Null(exception);
        Assert.Equal(0, usersA.DeleteCalls);
        Assert.Equal(0, usersB.DeleteCalls);
    }

    [Fact]
    public async Task DeleteRoleDialog_DeleteAfterEnvironmentSwitchBeforeConfirm_DoesNotDeleteOnEitherBackend()
    {
        // Arrange
        var rolesA = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "auditors", Name = "Auditors-A" }],
            DeletionImpact = SafeDeletionImpact("auditors")
        };
        var rolesB = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "auditors", Name = "Auditors-B" }],
            DeletionImpact = SafeDeletionImpact("auditors")
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, rolesA);
        backend.Map(BackendB, rolesB);
        Services.AddSingleton<IBackendApiClientProvider>(backend);
        Services.AddSingleton<IRoleDeletionService>(new RoleDeletionService(backend));
        Render<MudPopoverProvider>();
        var dialogs = Render<MudDialogProvider>();

        var dialogService = Services.GetRequiredService<IDialogService>();
        var deletion = dialogService.ShowRoleDeletionAsync(
            new RoleSummary { Id = "auditors", Name = "Auditors-A" },
            ReadyRoles);
        dialogs.WaitForAssertion(() => Assert.Contains("Delete Auditors-A", dialogs.Markup));

        // Act: switch after the dialog opened and before confirm.
        backend.Url = BackendB;
        await dialogs.InvokeAsync(() =>
            dialogs.FindAll("button").Single(button => button.TextContent.Contains("Delete Auditors-A", StringComparison.Ordinal)).Click());
        await deletion;

        // Assert
        Assert.Equal(0, rolesA.DeleteCalls);
        Assert.Equal(0, rolesB.DeleteCalls);
        Assert.Equal(0, rolesA.RemediateCalls);
        Assert.Equal(0, rolesB.RemediateCalls);
    }

    [Fact]
    public async Task DeleteRoleDialog_RemediateAfterEnvironmentSwitchBeforeConfirm_DoesNotWriteOnEitherBackend()
    {
        // Arrange
        var rolesA = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "auditors", Name = "Auditors-A" }],
            DeletionImpact = RemediableDeletionImpact("auditors")
        };
        var rolesB = new RecordingRolesApi
        {
            Roles = [new RoleSummary { Id = "auditors", Name = "Auditors-B" }],
            DeletionImpact = RemediableDeletionImpact("auditors")
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, rolesA);
        backend.Map(BackendB, rolesB);
        Services.AddSingleton<IBackendApiClientProvider>(backend);
        Services.AddSingleton<IRoleDeletionService>(new RoleDeletionService(backend));
        Render<MudPopoverProvider>();
        var dialogs = Render<MudDialogProvider>();

        var dialogService = Services.GetRequiredService<IDialogService>();
        var deletion = dialogService.ShowRoleDeletionAsync(
            new RoleSummary { Id = "auditors", Name = "Auditors-A" },
            ReadyRoles);
        dialogs.WaitForAssertion(() => Assert.Contains("Apply remediation", dialogs.Markup));

        var checkboxes = dialogs.FindAll("input[type=checkbox]");
        foreach (var checkbox in checkboxes)
        {
            await checkbox.ChangeAsync(true);
        }

        // Act: switch after the dialog opened and before confirm.
        backend.Url = BackendB;
        await dialogs.InvokeAsync(() =>
            dialogs.FindAll("button").Single(button => button.TextContent.Contains("Apply remediation", StringComparison.Ordinal)).Click());
        await deletion;

        // Assert
        Assert.Equal(0, rolesA.DeleteCalls);
        Assert.Equal(0, rolesB.DeleteCalls);
        Assert.Equal(0, rolesA.RemediateCalls);
        Assert.Equal(0, rolesB.RemediateCalls);
    }

    [Fact]
    public async Task UserEditor_UpdateAfterEnvironmentSwitch_DoesNotSendThePreviousDraftToTheNewBackend()
    {
        // Arrange
        var usersA = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "Alice-A" }]
        };
        var usersB = new RecordingUsersApi
        {
            Users = [new UserSummary { Id = "user-1", Name = "Bob-B" }]
        };
        var backend = new SwitchableBackendApiClientProvider();
        backend.Map(BackendA, usersA, EmptyRoles());
        backend.Map(BackendB, usersB, EmptyRoles());
        var access = new ControllableUserAccessService(ReadyUsers);
        var cache = new TestPermissionSnapshotCache();
        RegisterUserServices(access, backend, cache);

        var cut = Render<UserAdministrationAccessBoundary>(parameters =>
            parameters.Add(component => component.ChildContent, UserEditor("user-1")));

        cut.WaitForAssertion(() => Assert.Contains("Alice-A", cut.Markup));
        cut.FindAll("input[type='password']")[0].Change("from-a");

        // Act: switch while the access re-check is in flight.
        access.Block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Url = BackendB;
        cache.Invalidate();
        await access.WaitForCallAsync(2);

        // Assert: mutations stay disabled, so the previous draft cannot be saved to B.
        Assert.DoesNotContain(cut.FindAll("button"), button => button.TextContent.Contains("Save changes", StringComparison.Ordinal));
        Assert.Equal(0, usersA.UpdateCalls);
        Assert.Equal(0, usersB.UpdateCalls);

        // Act: finish the re-check so the editor remounts against B, then Save.
        access.Block.SetResult();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Bob-B", cut.Markup);
            Assert.DoesNotContain("Alice-A", cut.Markup);
        });

        cut.FindAll("button").Single(button => button.TextContent.Contains("Save changes", StringComparison.Ordinal)).Click();

        // Assert
        cut.WaitForAssertion(() => Assert.Equal(1, usersB.UpdateCalls));
        Assert.NotEqual("from-a", usersB.LastUpdate!.Password);
        Assert.Equal(0, usersA.UpdateCalls);
        Assert.Equal(0, usersA.CreateCalls);
        Assert.Equal(0, usersB.CreateCalls);
    }

    private void RegisterUserServices(
        IUserAdministrationAccessService access,
        IBackendApiClientProvider backend,
        IPermissionSnapshotCache cache)
    {
        Services.AddSingleton(access);
        Services.AddSingleton(backend);
        Services.AddSingleton(cache);
        Services.AddSingleton<IRoleAdministrationAccessService>(new TestRoleAccessService(ReadyRoles));
        Services.AddSingleton<IClipboard>(new HarnessClipboard());
        Render<MudPopoverProvider>();
    }

    private void RegisterRoleServices(
        IRoleAdministrationAccessService access,
        IBackendApiClientProvider backend,
        IPermissionSnapshotCache cache)
    {
        Services.AddSingleton(access);
        Services.AddSingleton(backend);
        Services.AddSingleton(cache);
        Services.AddSingleton<IRoleDeletionService>(new StubRoleDeletionService());
        Render<MudPopoverProvider>();
    }

    private static RenderFragment<UserAdministrationAccess> UserList =>
        access => builder =>
        {
            builder.OpenComponent<UserListSurface>(0);
            builder.AddAttribute(1, nameof(UserListSurface.Access), access);
            builder.CloseComponent();
        };

    private static RenderFragment<UserAdministrationAccess> UserEditor(string? id) =>
        access => builder =>
        {
            builder.OpenComponent<UserEditorSurface>(0);
            builder.AddAttribute(1, nameof(UserEditorSurface.Id), id);
            builder.AddAttribute(2, nameof(UserEditorSurface.Access), access);
            builder.CloseComponent();
        };

    private static RenderFragment<RoleAdministrationAccess> RoleList =>
        access => builder =>
        {
            builder.OpenComponent<RoleListSurface>(0);
            builder.AddAttribute(1, nameof(RoleListSurface.Access), access);
            builder.CloseComponent();
        };

    private static RenderFragment<RoleAdministrationAccess> RoleEditor(string roleId) =>
        access => builder =>
        {
            builder.OpenComponent<RoleEditorSurface>(0);
            builder.AddAttribute(1, nameof(RoleEditorSurface.RoleId), roleId);
            builder.AddAttribute(2, nameof(RoleEditorSurface.Access), access);
            builder.CloseComponent();
        };

    private static RecordingRolesApi EmptyRoles() => new();

    private static RecordingPermissionsApi EmptyPermissions() => new();

    private static RoleDeletionImpactResponse SafeDeletionImpact(string roleId) => new()
    {
        RoleId = roleId,
        DependencyVersion = "v1",
        CanDelete = true
    };

    private static RoleDeletionImpactResponse RemediableDeletionImpact(string roleId) => new()
    {
        RoleId = roleId,
        DependencyVersion = "v1",
        CanDelete = false,
        CanRemediate = true,
        EditableReferences =
        [
            new RoleDeletionDependencyResponse
            {
                Source = "external-authentication",
                OwnerId = "connection-a",
                OwnerKey = "Connection A"
            }
        ]
    };

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    private sealed class SwitchableBackendApiClientProvider : IBackendApiClientProvider
    {
        private readonly Dictionary<Uri, Dictionary<Type, object>> _apis = new();

        public Uri Url { get; set; } = BackendA;

        public void Map(Uri url, params object[] apis)
        {
            var map = new Dictionary<Type, object>();
            foreach (var api in apis)
            {
                foreach (var contract in api.GetType().GetInterfaces().Where(IsApiInterface))
                {
                    map[contract] = api;
                }
            }

            _apis[url] = map;
        }

        public ValueTask<T> GetApiAsync<T>(CancellationToken cancellationToken = default) where T : class =>
            ValueTask.FromResult((T)_apis[Url][typeof(T)]);

        private static bool IsApiInterface(Type type) => type.Name.EndsWith("Api", StringComparison.Ordinal);
    }

    private sealed class RecordingUsersApi : IUsersApi
    {
        public ICollection<UserSummary> Users { get; set; } = [];
        public CreateUserResponse Created { get; set; } = new();
        public int ListCalls { get; private set; }
        public int CreateCalls { get; private set; }
        public int UpdateCalls { get; private set; }
        public CreateUserRequest? LastCreate { get; private set; }
        public UpdateUserRequest? LastUpdate { get; private set; }

        public Task<ListUsersResponse> ListAsync(CancellationToken cancellationToken = default)
        {
            ListCalls++;
            return Task.FromResult(new ListUsersResponse { Users = Users });
        }

        public Task<CreateUserResponse> CreateAsync(CreateUserRequest request, CancellationToken cancellationToken = default)
        {
            CreateCalls++;
            LastCreate = request;
            return Task.FromResult(Created);
        }

        public Task<UserSummary> UpdateAsync(string id, UpdateUserRequest request, CancellationToken cancellationToken = default)
        {
            UpdateCalls++;
            LastUpdate = request;
            return Task.FromResult(new UserSummary { Id = id, Name = "updated" });
        }

        public int DeleteCalls { get; private set; }
        public string? LastDeletedId { get; private set; }

        public Task DeleteAsync(string id, CancellationToken cancellationToken = default)
        {
            DeleteCalls++;
            LastDeletedId = id;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingRolesApi : IRolesApi
    {
        public ICollection<RoleSummary> Roles { get; set; } = [];
        public UpdateRoleResponse Updated { get; set; } = new();
        public int ListCalls { get; private set; }
        public int UpdateCalls { get; private set; }
        public int DeleteCalls { get; private set; }
        public int RemediateCalls { get; private set; }
        public UpdateRoleRequest? LastUpdate { get; private set; }
        public RoleDeletionImpactResponse DeletionImpact { get; set; } = new()
        {
            CanDelete = true,
            DependencyVersion = "v1"
        };

        public Task<ListRolesResponse> ListAsync(CancellationToken cancellationToken = default)
        {
            ListCalls++;
            return Task.FromResult(new ListRolesResponse { Roles = Roles });
        }

        public Task<CreateRoleResponse> CreateAsync(CreateRoleRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<UpdateRoleResponse> UpdateAsync(string id, UpdateRoleRequest request, CancellationToken cancellationToken = default)
        {
            UpdateCalls++;
            LastUpdate = request;
            return Task.FromResult(Updated);
        }

        public Task DeleteAsync(string id, CancellationToken cancellationToken = default)
        {
            DeleteCalls++;
            return Task.CompletedTask;
        }

        public Task<RoleDeletionImpactResponse> GetDeletionImpactAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(DeletionImpact);

        public Task RemediateAndDeleteAsync(string id, RoleRemediationRequest request, CancellationToken cancellationToken = default)
        {
            RemediateCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingPermissionsApi : IPermissionsApi
    {
        public TaskCompletionSource<PermissionReachResponse>? ReachBlock { get; set; }
        public int ReachCalls { get; private set; }

        public Task<PermissionCatalogResponse> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new PermissionCatalogResponse());

        public async Task<PermissionReachResponse> GetReachAsync(string resource, CancellationToken cancellationToken = default)
        {
            ReachCalls++;
            if (ReachBlock != null)
            {
                return await ReachBlock.Task.WaitAsync(cancellationToken);
            }

            return new PermissionReachResponse { Resource = resource, Count = 0 };
        }
    }

    private sealed class HarnessClipboard : IClipboard
    {
        public Task CopyText(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
