using AngleSharp.Html.Dom;
using Bunit;
using Elsa.Studio.Contracts;
using Elsa.Studio.Security.Client;
using Elsa.Studio.Security.Components;
using Elsa.Studio.Security.Contracts;
using Elsa.Studio.Security.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using MudBlazor;
using Xunit;

namespace Elsa.Studio.Security.Tests;

public sealed class RoleEditorSurfaceTests : BunitContext, IAsyncLifetime
{
    public RoleEditorSurfaceTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
    }

    [Fact]
    public void EditSurfaceShowsDirectCoveredUnverifiedAndRepairStates()
    {
        var roles = new StubRolesApi
        {
            Response = new ListRolesResponse
            {
                Roles =
                [
                    new RoleSummary
                    {
                        Id = "auditors",
                        Name = "Auditors",
                        Permissions = ["workflows/definitions:update", "workflows/*:view", "WorkflowDefinitions:Publish"]
                    }
                ]
            }
        };
        var permissions = new StubPermissionsApi
        {
            Response = new PermissionCatalogResponse
            {
                Resources =
                [
                    new PermissionResourceDescriptor
                    {
                        Resource = "workflows/definitions",
                        DisplayName = "Definitions",
                        Description = "Workflow definitions.",
                        Category = "Workflows",
                        SupportedVerbs = ["view", "update"],
                        Verified = false
                    }
                ]
            }
        };
        Register(roles, permissions);

        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.RoleId, "auditors")
            .Add(x => x.Access, ReadyAccess));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Auditors", cut.Find("h1").TextContent.Trim());
            Assert.DoesNotContain("Edit role —", cut.Markup);
            Assert.DoesNotContain("Direct grant", cut.Markup);
            Assert.NotNull(cut.Find("[aria-label='workflows/definitions:update']"));
            Assert.Contains("Covered by workflows/*:view", cut.Markup);
            Assert.Contains("Unverified · verified:false", cut.Markup);
            Assert.Contains("WorkflowDefinitions:Publish", cut.Markup);
            Assert.Contains("Save changes is disabled until issues are resolved", cut.Markup);
        });
    }

    [Fact]
    public void ExplicitReplacementPersistsAnExactGrantEvenWhenCoveredByWildcard()
    {
        var roles = new StubRolesApi
        {
            Response = new ListRolesResponse
            {
                Roles =
                [
                    new RoleSummary
                    {
                        Id = "auditors",
                        Name = "Auditors",
                        Permissions = ["workflows/*:view", "legacy:grant"]
                    }
                ]
            },
            Updated = new UpdateRoleResponse
            {
                Id = "auditors",
                Name = "Auditors",
                Permissions = ["workflows/*:view", "workflows/definitions:view"]
            }
        };
        var permissions = new StubPermissionsApi
        {
            Response = new PermissionCatalogResponse
            {
                Resources =
                [
                    new PermissionResourceDescriptor
                    {
                        Resource = "workflows/definitions",
                        DisplayName = "Definitions",
                        Category = "Workflows",
                        SupportedVerbs = ["view"]
                    }
                ]
            }
        };
        Register(roles, permissions);

        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.RoleId, "auditors")
            .Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.Contains("legacy:grant", cut.Markup));

        cut.Find("input[placeholder='resource:verb or wildcard']").Change("workflows/definitions:view");
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Replace").Click();
        cut.FindAll("button").Single(x => x.TextContent.Contains("Save changes", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Equal(1, roles.UpdateCalls));
        Assert.Contains("workflows/definitions:view", roles.LastUpdate!.Permissions!);
    }

    [Fact]
    public async Task SaveIsSingleFlightWhileTheFirstRequestIsInProgress()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var roles = new StubRolesApi
        {
            Created = new CreateRoleResponse { Id = "new-role", Name = "New role" }
        };
        roles.CreateHandler = async cancellationToken =>
        {
            started.SetResult();
            await release.Task.WaitAsync(cancellationToken);
            return roles.Created;
        };
        Register(roles, new StubPermissionsApi());

        var cut = Render<RoleEditorSurface>(parameters => parameters.Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.Contains("New role", cut.Markup));
        cut.Find("input[aria-label='Role name']").Input("New role");
        var save = cut.FindAll("button").Single(x => x.TextContent.Contains("Create role", StringComparison.Ordinal));

        var first = save.ClickAsync();
        await Task.Yield();
        var currentSave = cut.FindAll("button").Single(x => x.TextContent.Contains("Saving", StringComparison.Ordinal));
        var second = currentSave.ClickAsync();
        await started.Task;
        release.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(1, roles.CreateCalls);
    }

    [Fact]
    public void ReachProviderFailureIsShownAsRecoverableGrantError()
    {
        var roles = new StubRolesApi();
        var permissions = new StubPermissionsApi();
        var provider = new StubBackendApiClientProvider(roles, permissions)
        {
            GetApiException = (type, count) => type == typeof(IPermissionsApi) && count > 1
                ? new InvalidOperationException("permissions provider unavailable")
                : null
        };
        Services.AddSingleton<IBackendApiClientProvider>(provider);
        Services.AddSingleton<IRoleDeletionService>(new StubRoleDeletionService());
        Render<MudPopoverProvider>();

        var cut = Render<RoleEditorSurface>(parameters => parameters.Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.Contains("New role", cut.Markup));
        cut.FindAll("[role='tab']").Single(x => x.TextContent.Contains("Advanced grants", StringComparison.OrdinalIgnoreCase)).Click();
        cut.Find("input[placeholder='workflows/*:view or *']").Change("workflows/*:view");
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Add").Click();

        Assert.Equal(2, provider.PermissionsApiCalls);
        cut.WaitForAssertion(() => Assert.Contains("Role administration is unavailable right now", cut.Markup));
    }

    [Fact]
    public void CreateSurface_WhenCreateAccessOpensAfterTheFirstLoad_FetchesThePermissionCatalog()
    {
        var permissions = new StubPermissionsApi { Response = IdentityCatalog() };
        Register(new StubRolesApi(), permissions);
        var deniedCreate = new RoleAdministrationAccess(
            RoleAdministrationAccessState.Ready, CanView: true, CanCreate: false, CanUpdate: false, CanDelete: false);

        var cut = Render<RoleEditorSurface>(parameters => parameters.Add(x => x.Access, deniedCreate));
        cut.WaitForAssertion(() => Assert.Contains("cannot create a role", cut.Markup, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, permissions.ListCalls);
        Assert.Empty(cut.FindAll("input[aria-label='identity/roles:view']"));

        cut.Render(parameters => parameters.Add(x => x.Access, ReadyAccess));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[aria-label='identity/roles:view']")));
        Assert.Equal(1, permissions.ListCalls);
    }

    [Fact]
    public void CreateSurfaceSendsNormalizedGrantsOnceAndNavigatesToCreatedRole()
    {
        var roles = new StubRolesApi
        {
            Created = new CreateRoleResponse { Id = "new-role", Name = "New role", Permissions = ["workflows/definitions:view"] }
        };
        var permissions = new StubPermissionsApi
        {
            Response = new PermissionCatalogResponse
            {
                Resources =
                [
                    new PermissionResourceDescriptor
                    {
                        Resource = "workflows/definitions",
                        DisplayName = "Definitions",
                        Category = "Workflows",
                        SupportedVerbs = ["view"]
                    }
                ]
            }
        };
        Register(roles, permissions);

        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.Contains("New role", cut.Markup));

        cut.Find("input[aria-label='Role name']").Input("  New role  ");
        cut.Find("input[aria-label='workflows/definitions:view']").Change(true);
        cut.FindAll("button").Single(x => x.TextContent.Contains("Create role", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.EndsWith("/security/roles/new-role", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal));
        Assert.Equal(1, roles.CreateCalls);
        Assert.Equal("New role", roles.LastCreate!.Name);
        Assert.Equal(["workflows/definitions:view"], roles.LastCreate.Permissions);
    }

    [Fact]
    public void EditDeleteAction_OpensTheSameSharedDeletionDialog()
    {
        var roles = new StubRolesApi
        {
            Response = new ListRolesResponse
            {
                Roles = [new RoleSummary { Id = "auditors", Name = "Auditors" }]
            }
        };
        Register(roles, new StubPermissionsApi());
        var provider = Render<MudDialogProvider>();
        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.RoleId, "auditors")
            .Add(x => x.Access, ReadyAccess with { CanDelete = true }));
        cut.WaitForAssertion(() => Assert.Equal("Auditors", cut.Find("h1").TextContent.Trim()));

        cut.FindAll("button").Single(x => x.TextContent.Contains("Delete role", StringComparison.Ordinal)).Click();

        provider.WaitForAssertion(() =>
            Assert.Equal("auditors", provider.FindComponent<DeleteRoleDialog>().Instance.RoleId));
    }

    [Fact]
    public void SuccessfulAdvancedGrantClearsAnEarlierValidationError()
    {
        Register(new StubRolesApi(), new StubPermissionsApi());
        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.Contains("New role", cut.Markup));

        cut.FindAll("[role='tab']").Single(x => x.TextContent.Contains("Advanced grants", StringComparison.OrdinalIgnoreCase)).Click();
        cut.Find("input[placeholder='workflows/*:view or *']").Change("not-a-grant");
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Add").Click();
        Assert.Contains("Enter a valid grant", cut.Markup);

        cut.Find("input[placeholder='workflows/*:view or *']").Change("workflows/*:view");
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Add").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("Enter a valid grant", cut.Markup);
            Assert.Contains("workflows/*:view", cut.Markup);
        });
    }

    [Fact]
    public void SelectAll_WithAnActiveFilter_GrantsOnlyTheVisibleResources()
    {
        Register(new StubRolesApi(), new StubPermissionsApi { Response = IdentityCatalog() });

        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[aria-label='identity/roles:view']")));

        cut.Find("input[placeholder='Name, ID, or permission']").Input("identity/roles");
        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll("input[aria-label='identity/roles:view']"));
            Assert.Empty(cut.FindAll("input[aria-label='identity/applications:view']"));
            Assert.Empty(cut.FindAll("input[aria-label='identity/users:view']"));
        });

        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Select all").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.True(IsPermissionChecked(cut, "identity/roles:view"));
            Assert.True(IsPermissionChecked(cut, "identity/roles:create"));
            Assert.True(IsPermissionChecked(cut, "identity/roles:update"));
            Assert.Contains("3 direct · 3 permissions", cut.Markup);
            Assert.DoesNotContain("9 direct", cut.Markup);
        });

        cut.Find("input[placeholder='Name, ID, or permission']").Input(string.Empty);
        cut.WaitForAssertion(() =>
        {
            Assert.True(IsPermissionChecked(cut, "identity/roles:view"));
            Assert.True(IsPermissionChecked(cut, "identity/roles:create"));
            Assert.True(IsPermissionChecked(cut, "identity/roles:update"));
            Assert.False(IsPermissionChecked(cut, "identity/applications:view"));
            Assert.False(IsPermissionChecked(cut, "identity/applications:create"));
            Assert.False(IsPermissionChecked(cut, "identity/applications:update"));
            Assert.False(IsPermissionChecked(cut, "identity/users:view"));
            Assert.False(IsPermissionChecked(cut, "identity/users:create"));
            Assert.False(IsPermissionChecked(cut, "identity/users:update"));
        });
    }

    [Fact]
    public void SelectAll_TogglesToDeselectForTheVisibleSet()
    {
        Register(new StubRolesApi(), new StubPermissionsApi { Response = IdentityCatalog() });

        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[aria-label='identity/roles:view']")));

        cut.Find("input[placeholder='Name, ID, or permission']").Input("identity/roles");
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), x => x.TextContent.Trim() == "Select all"));

        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Select all").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.True(IsPermissionChecked(cut, "identity/roles:view"));
            Assert.Contains(cut.FindAll("button"), x => x.TextContent.Trim() == "Deselect");
        });

        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Deselect").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.False(IsPermissionChecked(cut, "identity/roles:view"));
            Assert.False(IsPermissionChecked(cut, "identity/roles:create"));
            Assert.False(IsPermissionChecked(cut, "identity/roles:update"));
            Assert.Contains(cut.FindAll("button"), x => x.TextContent.Trim() == "Select all");
        });
    }

    [Fact]
    public void Deselect_PreservesExactGrantsThatAreAlsoCoveredByAWildcard()
    {
        Register(new StubRolesApi
        {
            Response = new ListRolesResponse
            {
                Roles =
                [
                    new RoleSummary
                    {
                        Id = "auditors",
                        Name = "Auditors",
                        Permissions = ["identity/*:view", "identity/roles:view", "identity/roles:create", "identity/roles:update"]
                    }
                ]
            }
        }, new StubPermissionsApi { Response = IdentityCatalog() });

        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.RoleId, "auditors")
            .Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.True(IsPermissionChecked(cut, "identity/roles:view")));

        cut.Find("input[placeholder='Name, ID, or permission']").Input("identity/roles");
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), x => x.TextContent.Trim() == "Deselect"));

        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Deselect").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.True(IsPermissionChecked(cut, "identity/roles:view"));
            Assert.False(IsPermissionChecked(cut, "identity/roles:create"));
            Assert.False(IsPermissionChecked(cut, "identity/roles:update"));
        });
    }

    [Fact]
    public void PermissionCounter_HidesAtZeroAndShowsSelectedCount()
    {
        Register(new StubRolesApi(), new StubPermissionsApi { Response = IdentityCatalog() });

        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[aria-label='identity/roles:view']")));

        Assert.DoesNotContain("0 selected", cut.Markup);
        Assert.DoesNotContain("0 direct", cut.Markup);
        Assert.DoesNotContain("Select concrete permissions", cut.Markup);
        Assert.DoesNotContain("Core generates the role ID", cut.Markup);

        cut.Find("input[aria-label='identity/roles:view']").Change(true);

        cut.WaitForAssertion(() => Assert.Contains("1 selected", cut.Markup));
    }

    [Fact]
    public void ExactGrantCoveredByAWildcard_ShowsOneNotePerResource()
    {
        var roles = new StubRolesApi
        {
            Response = new ListRolesResponse
            {
                Roles =
                [
                    new RoleSummary
                    {
                        Id = "auditors",
                        Name = "Auditors",
                        Permissions = ["identity/roles:*", "identity/roles:view", "identity/roles:create", "identity/roles:update"]
                    }
                ]
            }
        };
        Register(roles, new StubPermissionsApi { Response = IdentityCatalog() });

        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.RoleId, "auditors")
            .Add(x => x.Access, ReadyAccess));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(1, CountOccurrences(cut.Markup, "Also covered by identity/roles:*"));
            Assert.DoesNotContain(">Covered by identity/roles:*", cut.Markup);
        });
    }

    [Fact]
    public void AdvancedGrants_UseASingleWildcardChipAndSingularResourceCopy()
    {
        Register(new StubRolesApi(), new StubPermissionsApi());
        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.Contains("New role", cut.Markup));

        cut.FindAll("[role='tab']").Single(x => x.TextContent.Contains("Advanced grants", StringComparison.OrdinalIgnoreCase)).Click();
        Assert.Contains("No wildcards.", cut.Markup);
        Assert.DoesNotContain("Advanced grants are stored independently", cut.Markup);

        cut.Find("input[placeholder='workflows/*:view or *']").Change("workflows/*:view");
        ClickButton(cut, "Add");

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Wildcard", cut.Markup);
            Assert.Contains("resource today", cut.Markup);
            Assert.DoesNotContain("resources today", cut.Markup);
            Assert.DoesNotContain("Verb wildcard", cut.Markup);
            Assert.DoesNotContain("Broad access", cut.Markup);
        });
    }

    [Fact]
    public void ExactPermissionSearch_MatchesTheFullPermissionIdentifier()
    {
        Register(new StubRolesApi(), new StubPermissionsApi
        {
            Response = new PermissionCatalogResponse
            {
                Resources =
                [
                    new PermissionResourceDescriptor
                    {
                        Resource = "workflows/definitions/labels",
                        DisplayName = "Definition labels",
                        Category = "Workflows",
                        SupportedVerbs = ["view"]
                    }
                ]
            }
        });

        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.Access, ReadyAccess));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[aria-label='workflows/definitions/labels:view']")));

        cut.Find("input[placeholder='Name, ID, or permission']").Input("workflows/definitions/labels:view");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[aria-label='workflows/definitions/labels:view']")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditingAnAdvancedGrantReplacesItInPlaceAndPersistsIt(bool pressEnter)
    {
        var (cut, roles) = RenderRoleWithAdvancedGrants();
        StartEditing(cut, "secrets/*:view");

        EditInput(cut, "secrets/*:view").Input("secrets/*:update");
        if (pressEnter)
            EditInput(cut, "secrets/*:view").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        else
            ClickButton(cut, "Save");

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("input[aria-label^='Edit advanced grant']"));
            Assert.Single(cut.FindAll("button[aria-label='Remove advanced grant secrets/*:update']"));
            Assert.Empty(cut.FindAll("button[aria-label='Remove advanced grant secrets/*:view']"));
            Assert.Equal(["secrets/*:update", "workflows/*:view"], RenderedGrants(cut));
        });

        ClickButton(cut, "Save changes");
        cut.WaitForAssertion(() => Assert.Equal(1, roles.UpdateCalls));
        Assert.Equal(["secrets/*:update", "workflows/*:view"], roles.LastUpdate!.Permissions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellingAnAdvancedGrantEditRestoresTheOriginal(bool pressEscape)
    {
        var (cut, _) = RenderRoleWithAdvancedGrants();
        StartEditing(cut, "secrets/*:view");

        EditInput(cut, "secrets/*:view").Input("secrets/*:update");
        if (pressEscape)
            EditInput(cut, "secrets/*:view").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        else
            ClickButton(cut, "Cancel", within: ".role-grant-edit");

        Assert.Empty(cut.FindAll("input[aria-label^='Edit advanced grant']"));
        Assert.Equal(["secrets/*:view", "workflows/*:view"], RenderedGrants(cut));
        StartEditing(cut, "secrets/*:view");
        Assert.Equal("secrets/*:view", EditInput(cut, "secrets/*:view").GetAttribute("value"));
    }

    [Theory]
    [InlineData("not-a-grant", "Enter a valid grant. Wildcards may be *, a trailing resource /*, or the entire verb *.")]
    [InlineData("workflows/definitions:view", "This is an exact permission. Select it on the Exact permissions tab.")]
    [InlineData(" workflows/*:view ", "workflows/*:view is already an advanced grant.")]
    public void InvalidAdvancedGrantEditShowsTheSameErrorAsAddAndKeepsTheOriginal(string draft, string expectedError)
    {
        var (cut, _) = RenderRoleWithAdvancedGrants();

        cut.Find("input[placeholder='workflows/*:view or *']").Change(draft);
        ClickButton(cut, "Add");
        Assert.Contains(expectedError, cut.Markup);

        StartEditing(cut, "secrets/*:view");
        EditInput(cut, "secrets/*:view").Input(draft);
        ClickButton(cut, "Save");

        Assert.Contains(expectedError, cut.Find(".role-grant-edit").TextContent);
        EditInput(cut, "secrets/*:view").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Equal(["secrets/*:view", "workflows/*:view"], RenderedGrants(cut));
    }

    [Fact]
    public void SavingAnUnchangedAdvancedGrantLeavesEditModeWithoutChanges()
    {
        var (cut, _) = RenderRoleWithAdvancedGrants();
        StartEditing(cut, "secrets/*:view");

        EditInput(cut, "secrets/*:view").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        Assert.Empty(cut.FindAll("input[aria-label^='Edit advanced grant']"));
        Assert.DoesNotContain("already an advanced grant", cut.Markup);
        Assert.Equal(["secrets/*:view", "workflows/*:view"], RenderedGrants(cut));
    }

    [Fact]
    public void OnlyOneAdvancedGrantIsEditableAtATime()
    {
        var (cut, _) = RenderRoleWithAdvancedGrants();
        StartEditing(cut, "secrets/*:view");

        StartEditing(cut, "workflows/*:view");

        Assert.Single(cut.FindAll("input[aria-label^='Edit advanced grant']"));
        Assert.Single(cut.FindAll("input[aria-label='Edit advanced grant workflows/*:view']"));
    }

    [Fact]
    public void SwitchingToAnotherAdvancedGrantAppliesTheOpenEdit()
    {
        var (cut, _) = RenderRoleWithAdvancedGrants();
        StartEditing(cut, "secrets/*:view");
        EditInput(cut, "secrets/*:view").Input("secrets/*:update");

        StartEditing(cut, "workflows/*:view");

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll("input[aria-label='Edit advanced grant workflows/*:view']"));
            Assert.Contains("secrets/*:update", RenderedGrants(cut));
        });
    }

    [Fact]
    public void SwitchingAwayFromAnInvalidAdvancedGrantEditKeepsItOpen()
    {
        var (cut, _) = RenderRoleWithAdvancedGrants();
        StartEditing(cut, "secrets/*:view");
        EditInput(cut, "secrets/*:view").Input("not a grant");

        StartEditing(cut, "workflows/*:view");

        cut.WaitForAssertion(() => Assert.Contains("Enter a valid grant.", cut.Markup));
        Assert.Single(cut.FindAll("input[aria-label^='Edit advanced grant']"));
        Assert.Single(cut.FindAll("input[aria-label='Edit advanced grant secrets/*:view']"));
    }

    [Fact]
    public void EditingTheDraftClearsAnEarlierValidationError()
    {
        var (cut, _) = RenderRoleWithAdvancedGrants();
        StartEditing(cut, "secrets/*:view");
        EditInput(cut, "secrets/*:view").Input("not a grant");
        ClickButton(cut, "Save");
        cut.WaitForAssertion(() => Assert.Contains("Enter a valid grant.", cut.Markup));

        EditInput(cut, "secrets/*:view").Input("secrets/*:update");

        cut.WaitForAssertion(() => Assert.DoesNotContain("Enter a valid grant.", cut.Markup));
    }

    [Fact]
    public void ReadOnlyRoleDoesNotOfferAdvancedGrantEditing()
    {
        var (cut, _) = RenderRoleWithAdvancedGrants(ReadyAccess with { CanUpdate = false });

        Assert.Equal(["secrets/*:view", "workflows/*:view"], RenderedGrants(cut));
        Assert.Empty(cut.FindAll("button[aria-label^='Edit advanced grant']"));
        Assert.Empty(cut.FindAll("button[aria-label^='Remove advanced grant']"));
    }

    [Fact]
    public void ExactGrantAlsoCoveredByAWildcardSaysSo()
    {
        var roles = new StubRolesApi
        {
            Response = new ListRolesResponse
            {
                Roles = [new RoleSummary { Id = "auditors", Name = "Auditors", Permissions = ["workflows/*:view", "workflows/definitions:view"] }]
            }
        };
        var permissions = new StubPermissionsApi
        {
            Response = new PermissionCatalogResponse
            {
                Resources =
                [
                    new PermissionResourceDescriptor
                    {
                        Resource = "workflows/definitions",
                        DisplayName = "Definitions",
                        Category = "Workflows",
                        SupportedVerbs = ["view"]
                    }
                ]
            }
        };
        Register(roles, permissions);

        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.RoleId, "auditors")
            .Add(x => x.Access, ReadyAccess));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Also covered by workflows/*:view", cut.Markup);
            Assert.DoesNotContain(">Covered by workflows/*:view", cut.Markup);
        });
    }

    [Fact]
    public void SavingTheRoleAppliesAnOpenAdvancedGrantEdit()
    {
        var (cut, roles) = RenderRoleWithAdvancedGrants();
        StartEditing(cut, "secrets/*:view");
        EditInput(cut, "secrets/*:view").Input("secrets/*:update");

        ClickButton(cut, "Save changes");

        cut.WaitForAssertion(() => Assert.Equal(1, roles.UpdateCalls));
        Assert.Equal(["secrets/*:update", "workflows/*:view"], roles.LastUpdate!.Permissions);
    }

    [Fact]
    public void SavingTheRoleWithAnInvalidOpenAdvancedGrantEditKeepsTheEditOpenAndDoesNotSave()
    {
        var (cut, roles) = RenderRoleWithAdvancedGrants();
        StartEditing(cut, "secrets/*:view");
        EditInput(cut, "secrets/*:view").Input("not a grant");

        ClickButton(cut, "Save changes");

        cut.WaitForAssertion(() => Assert.Contains("Enter a valid grant.", cut.Markup));
        Assert.Single(cut.FindAll("input[aria-label='Edit advanced grant secrets/*:view']"));
        Assert.Equal(0, roles.UpdateCalls);
    }

    private (IRenderedComponent<RoleEditorSurface> Cut, StubRolesApi Roles) RenderRoleWithAdvancedGrants(RoleAdministrationAccess? access = null)
    {
        var roles = new StubRolesApi
        {
            Response = new ListRolesResponse
            {
                Roles = [new RoleSummary { Id = "auditors", Name = "Auditors", Permissions = ["workflows/*:view", "secrets/*:view"] }]
            }
        };
        Register(roles, new StubPermissionsApi());
        var cut = Render<RoleEditorSurface>(parameters => parameters
            .Add(x => x.RoleId, "auditors")
            .Add(x => x.Access, access ?? ReadyAccess));
        cut.WaitForAssertion(() => Assert.Equal("Auditors", cut.Find("h1").TextContent.Trim()));
        cut.FindAll("[role='tab']").Single(x => x.TextContent.Contains("Advanced grants", StringComparison.OrdinalIgnoreCase)).Click();
        return (cut, roles);
    }

    private static void StartEditing(IRenderedComponent<RoleEditorSurface> cut, string grant) =>
        cut.Find($"button[aria-label='Edit advanced grant {grant}']").Click();

    private static AngleSharp.Dom.IElement EditInput(IRenderedComponent<RoleEditorSurface> cut, string grant) =>
        cut.Find($"input[aria-label='Edit advanced grant {grant}']");

    private static bool IsPermissionChecked(IRenderedComponent<RoleEditorSurface> cut, string permission) =>
        ((IHtmlInputElement)cut.Find($"input[aria-label='{permission}']")).IsChecked;

    private static int CountOccurrences(string markup, string value)
    {
        var count = 0;
        for (var index = 0; (index = markup.IndexOf(value, index, StringComparison.Ordinal)) >= 0; index += value.Length)
            count++;
        return count;
    }

    private static PermissionCatalogResponse IdentityCatalog() =>
        new()
        {
            Resources =
            [
                Resource("identity/roles", "Roles", "view", "create", "update"),
                Resource("identity/applications", "Applications", "view", "create", "update"),
                Resource("identity/users", "Users", "view", "create", "update")
            ]
        };

    private static PermissionResourceDescriptor Resource(string resource, string displayName, params string[] verbs) =>
        new()
        {
            Resource = resource,
            DisplayName = displayName,
            Category = "Identity",
            SupportedVerbs = verbs
        };

    private static void ClickButton(IRenderedComponent<RoleEditorSurface> cut, string text, string within = "") =>
        cut.FindAll($"{within} button".Trim()).Single(x => x.TextContent.Trim() == text).Click();

    private static IReadOnlyList<string> RenderedGrants(IRenderedComponent<RoleEditorSurface> cut) =>
        cut.FindAll(".role-reach-title .role-code").Select(x => x.TextContent.Trim()).ToArray();

    private void Register(IRolesApi roles, IPermissionsApi permissions)
    {
        Services.AddSingleton<IBackendApiClientProvider>(new StubBackendApiClientProvider(roles, permissions));
        Services.AddSingleton<IRoleDeletionService>(new StubRoleDeletionService());
        Render<MudPopoverProvider>();
    }

    private static RoleAdministrationAccess ReadyAccess =>
        new(RoleAdministrationAccessState.Ready, CanView: true, CanCreate: true, CanUpdate: true, CanDelete: false);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await base.DisposeAsync();

    private sealed class StubBackendApiClientProvider(IRolesApi roles, IPermissionsApi permissions) : IBackendApiClientProvider
    {
        public Uri Url { get; } = new("https://localhost/");
        public Func<Type, int, Exception?>? GetApiException { get; init; }
        public int PermissionsApiCalls => _permissionsApiCalls;
        private int _permissionsApiCalls;

        public ValueTask<T> GetApiAsync<T>(CancellationToken cancellationToken = default) where T : class
        {
            var count = typeof(T) == typeof(IPermissionsApi) ? ++_permissionsApiCalls : 0;
            var exception = GetApiException?.Invoke(typeof(T), count);
            if (exception is not null)
                return ValueTask.FromException<T>(exception);

            return ValueTask.FromResult(typeof(T) == typeof(IRolesApi) ? (T)(object)roles : (T)(object)permissions);
        }
    }

    private sealed class StubRolesApi : IRolesApi
    {
        public ListRolesResponse Response { get; set; } = new();
        public CreateRoleResponse Created { get; set; } = new();
        public int CreateCalls { get; private set; }
        public CreateRoleRequest? LastCreate { get; private set; }
        public int UpdateCalls { get; private set; }
        public UpdateRoleRequest? LastUpdate { get; private set; }
        public Func<CancellationToken, Task<CreateRoleResponse>>? CreateHandler { get; set; }
        public UpdateRoleResponse Updated { get; set; } = new();

        public Task<ListRolesResponse> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult(Response);

        public Task<CreateRoleResponse> CreateAsync(CreateRoleRequest request, CancellationToken cancellationToken = default)
        {
            CreateCalls++;
            LastCreate = request;
            return CreateHandler?.Invoke(cancellationToken) ?? Task.FromResult(Created);
        }

        public Task<UpdateRoleResponse> UpdateAsync(string id, UpdateRoleRequest request, CancellationToken cancellationToken = default)
        {
            UpdateCalls++;
            LastUpdate = request;
            return Task.FromResult(Updated);
        }
        public Task DeleteAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RoleDeletionImpactResponse> GetDeletionImpactAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RemediateAndDeleteAsync(string id, RoleRemediationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubPermissionsApi : IPermissionsApi
    {
        public PermissionCatalogResponse Response { get; set; } = new();
        public int ListCalls { get; private set; }

        public Task<PermissionCatalogResponse> ListAsync(CancellationToken cancellationToken = default)
        {
            ListCalls++;
            return Task.FromResult(Response);
        }

        public Task<PermissionReachResponse> GetReachAsync(string resource, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PermissionReachResponse { Resource = resource, Covers = ["workflows/definitions"], Count = 1 });
    }

}
