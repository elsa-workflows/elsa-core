# User task actions editor: plan

The files, tests and verification of the editor [spec.md](spec.md) describes, delivered in one pull request that
closes [#8763](https://github.com/elsa-workflows/elsa-core/issues/8763). One pull request, because the server hint
without the Studio handler would leave the repository's own Blazor hosts showing "Unsupported UI hint" for the input.

## Backend dependency

The editor needs a Core that sets the `user-task-actions` hint on `UserTask.ActionDefinitions`, added by this change.
Against an older Core the input keeps its `DropDown` hint and the editor is not used (spec.md, "Version combinations").
The server already reads the JSON the editor writes since
[#8787](https://github.com/elsa-workflows/elsa-core/pull/8787); no other server change is needed.

The User Tasks API is not called by the editor. It works on the workflow definition only, through `InputsTab`.

## Files

Server (`core/`):

- `src/modules/Elsa.UserTasks/Activities/UserTask.cs`: a `private const string ActionsUIHint = "user-task-actions"`
  and `UIHint = ActionsUIHint` on the existing `[Input]` of `ActionDefinitions`. `Description`, `DefaultSyntax` and
  `SupportedSyntaxes` are unchanged. The describer uses the attribute's `UIHint` before any rule by type
  (`core/src/modules/Elsa.Workflows.Core/Services/ActivityDescriber.cs:227-228`).
- `docs/user-tasks.md`: labels are plain text in workflow JSON; the editor's key rules, the `Done` warning and the
  default `Complete` action; the hint and its registration by `AddUserTasksModule`.

Studio (`studio/src/modules/Elsa.Studio.UserTasks/`):

- `Models/UserTaskModels.cs`: `UserTaskInputUIHints.Actions`.
- `Handlers/UserTaskActionsHandler.cs` (new): the `IUIHintHandler`.
- `Components/UserTaskActionsEditor.razor` and `.razor.cs` (new): the editor.
- `Components/UserTaskActionsJson.cs` (new, `internal`): reading, writing and validation, with `UserTaskActionRow` and
  `UserTaskActionProblem`. It has no UI dependency, so it is tested without rendering.
- `Extensions/ServiceCollectionExtensions.cs`: `.AddUIHintHandler<UserTaskActionsHandler>()` in `AddUserTasksModule`.
- `Elsa.Studio.UserTasks.csproj`: `InternalsVisibleTo` for `Elsa.Studio.UserTasks.Tests`, as
  `Elsa.Studio.Workflows.csproj` does.

The module already references `Elsa.Studio.Shared` and `Elsa.Studio.Workflows`. No new package and no project is added
to the solution. `Elsa.Studio.Translations` does not change: the new texts are English localizer keys, which the resx
provider returns as they are when no entry exists
(`studio/src/framework/Elsa.Studio.Translations/ResxLocalizationProvider.cs:15`).

## Steps

One commit per step; each builds and passes its tests.

1. **Contract guards.** T2 and T3, which pass on `main` unchanged because the server reads this JSON since #8787.
2. **Server hint.** `UserTask.cs` and T1.
3. **Reader, writer and validation.** `UserTaskActionsJson.cs`, `InternalsVisibleTo`, and T4. Nothing uses it yet.
4. **Editor, handler, constant and registration**, and T5.
5. **Component tests.** The bUnit reference and T6.
6. **Browser test.** `studio/test/browser/UserTaskActions/`, T7.
7. **Docs.** `core/docs/user-tasks.md`.

Fixes found in review follow as separate commits. This spec and plan are in a commit of their own.

## Tests

T2, T3 and T4 use the same logical fixture: one action with a label, one without, and one with `metadata`. The server
and Studio tests are in different projects and share no code, so each declares its JSON text by hand, T4 checks that
`Write` produces exactly that text, and a comment on each side points to the other.

| # | Project and file | What it proves | Before the change |
|---|---|---|---|
| T1 | `core/test/unit/Elsa.UserTasks.UnitTests`, `UserTasksFeatureActivityRegistrationTests.cs` | The `Elsa.UserTask` descriptor exposes `ActionDefinitions` with `UIHint == "user-task-actions"`, `DefaultSyntax == "Literal"` and `IsWrapped`. | Fails: the hint is `dropdown`. |
| T2 | `core/test/unit/Elsa.UserTasks.UnitTests`, `UserTaskActionDefinitionJsonTests.cs` | Activity JSON with the value as an array (what the editor sends) and as JSON text (what the server returns) survives `IActivitySerializer` with the same meaning (`JsonNode.DeepEquals` on the parsed value), and converts to the expected keys, labels (a missing label resolves to the key) and `metadata`. | Passes: a contract guard. |
| T3 | `core/test/integration/Elsa.Bpmn.Interchange.IntegrationTests`, `Scenarios/Runtime/BpmnUserTaskTests.cs` | A `UserTask` built from the editor's JSON, bound to BPMN and published, offers the actions with their labels (a missing label shows the key) and, completed with `approved` through `IUserTaskManager`, takes the `approved` flow. | Passes: a contract guard. |
| T4 | `studio/src/modules/Elsa.Studio.UserTasks.Tests`, `UserTaskActionsJsonTests.cs` | Every row of the read tables in spec.md; `metadata` and unknown properties kept; `label` omitted when empty; property order; two writes of the same rows do not throw and leave `Source` unchanged; the fixture text; `Problems` for empty, repeated and reserved keys with their rows; `CanCommit` for the stored `a`/`A` cases and for a new row. | Does not compile. |
| T5 | same project, `UserTaskActionsHandlerTests.cs` | The handler supports the hint ignoring case and no other hint, its `UISyntax` is `Literal`, and `AddUserTasksModule` registers it as an `IUIHintHandler`. | Does not compile. |
| T6 | same project, `UserTaskActionsEditorTests.cs` (bUnit) | With `ExpressionInput` replaced by a stand-in that renders its child content (the `ComponentFactories` pattern of `BpmnModelerBindingSectionTests.cs`) and the value as a `JsonElement` string: rows shown; a refused edit saves nothing and reverts (a refused new row is dropped); a stored-problem edit that does not worsen it saves; only the confirmed row is trimmed; add, remove, move and row switching disabled during an edit; a render during an edit keeps the edit; a syntax switch during an edit drops it; a failing save shows a generic message; the `Done` warning; the stored-problem alert; read-only disables everything; the `Object` syntax and an unreadable value show the warning and save nothing until replaced. | Does not compile. |
| T7 | `studio/test/browser/UserTaskActions/` (Playwright, black box, local only) | In a real Server Studio against a Modular Core, in the flowchart designer: add two actions (one without a label), move one, and read the saved definition through the API. The value may come back as text or array; the test parses it, compares it with the expected list and checks the type is `Literal`. | Fails with Core and Studio from `main` (the empty drop-down appears); passes with both from this branch. A mixed pair is not a baseline. |

T7 covers the flowchart designer only. The BPMN "Performed by" panel renders the same `InputsTab`
(`studio/src/modules/Elsa.Studio.Workflows/DiagramDesigners/Bpmn/BpmnPerformedByPanel.razor:107`), which picks the
editor by UI hint, and the binding draft passes each input's JSON node through unchanged; T3 covers the server side of
the BPMN case, and the manual checks below cover the panel.

### How to run

From the repository root:

```bash
dotnet build Elsa.Core.slnf
dotnet build Elsa.Studio.slnf
dotnet test core/test/unit/Elsa.UserTasks.UnitTests/Elsa.UserTasks.UnitTests.csproj -f net10.0
dotnet test core/test/integration/Elsa.Bpmn.Interchange.IntegrationTests/Elsa.Bpmn.Interchange.IntegrationTests.csproj -f net10.0 --filter "FullyQualifiedName~BpmnUserTaskTests"
dotnet test studio/src/modules/Elsa.Studio.UserTasks.Tests/Elsa.Studio.UserTasks.Tests.csproj
./build.cmd Compile Test --solution Elsa.sln
```

T7 needs both hosts running; `studio/test/browser/UserTaskActions/README.md` gives the host topology, the environment
variables for the credentials and the baseline.

### CI

T1 to T6 run in the `ubuntu-latest` job on every pull request. T7 does not run in CI: the `studio-clientlibs` job runs
the `DesignerHover` and `BpmnDesigner` suites, neither of which starts a Core or Studio host, and no filter in
`scripts/ci/pr-paths.json` covers the new directory. Running it in CI would need both hosts on the runner and changes
to `pr.yml` and `pr-paths.json`, which are out of scope.

T7's `package-lock.json` is covered by the recursive OSV-Scanner run on `main`; `.github/dependabot.yml` lists npm only
for `/studio/react`, so Dependabot does not update it.

## Verification

To be completed before the pull request leaves draft.

### Automated

| Command | Result |
|---|---|
| `dotnet build Elsa.Core.slnf` | |
| `dotnet build Elsa.Studio.slnf` | |
| T1 and T2 (`Elsa.UserTasks.UnitTests`, `net10.0`) | |
| T3 (`BpmnUserTaskTests`, `net10.0`) | |
| T4 to T6 (`Elsa.Studio.UserTasks.Tests`) | |
| T7 against `main` (expected to fail) | |
| T7 against this branch | |
| `./build.cmd Compile Test --solution Elsa.sln` | |

### Backend state used

| Item | Value |
|---|---|
| Core commit | |
| Core host | `core/src/apps/Elsa.ModularServer.Web` |
| Shell features | `UserTasksFeature`, `SqliteUserTasksPersistenceShellFeature` |
| Studio hosts | `Elsa.Studio.Host.Server`, `Elsa.Studio.Host.Wasm` |

### Manual checks

In the Server and WASM hosts, unless a check says otherwise:

| Check | Server | WASM |
|---|---|---|
| Empty list: the default `Complete` note; add the first action | | |
| 20 actions; a 200-character label wraps | | |
| A repeated key (another case) is refused and reverted | | |
| A `Done` key shows the warning and saves | | |
| A `Timeout` key is refused | | |
| Stored keys `a` and `A` (pasted JSON): the alert lists them; changing only the label of `a` saves and the alert stays; changing the key `a` to `b` saves and clears the alert | | |
| An unreadable stored value: the warning, the stored text, and "Replace with an empty list" | | |
| A stored `Object` expression shows the unreadable state | | |
| Switching to JavaScript or C# shows Monaco and hides the editor; switching back to "Default" reads the value again as JSON text | | |
| Selecting another activity during an edit drops the unconfirmed edit | | |
| A read-only workflow: everything disabled, nothing saved | | |
| Flowchart designer and BPMN "Performed by" panel | | |
| Save and reload: the value comes back as JSON text and the editor shows the same rows | | |
