# User task actions editor

A Blazor Studio editor for the `ActionDefinitions` input of the `UserTask` activity
([#8763](https://github.com/elsa-workflows/elsa-core/issues/8763)). Since
[#8787](https://github.com/elsa-workflows/elsa-core/pull/8787) the server reads action definitions from workflow JSON;
this change adds the UI hint on the server and the list editor in `Elsa.Studio.UserTasks`. The files, tests and
verification are in [plan.md](plan.md). The User Tasks feature itself is specified in
`core/docs/specs/013-user-tasks/`.

Line references are to `main` at `9df449e90`, the base of this change. They describe the code before the change unless
a file is new.

## Problem

`ActionDefinitions` has no UI hint (`core/src/modules/Elsa.UserTasks/Activities/UserTask.cs:44-45`). Its type is a
collection, so the activity describer falls back to `DropDown`
(`core/src/modules/Elsa.Workflows.Core/Services/ActivityDescriber.cs:225-237`), and the static drop-down provider fills
options only for enums (`core/src/modules/Elsa.Workflows.Core/UIHints/Dropdown/StaticDropDownOptionsProvider.cs:29-35`).
Studio shows an empty drop-down, in the flowchart designer and in the BPMN "Performed by" panel, which renders the same
input editors (`studio/docs/specs/bpmn-designer-contract/contract.md:211-212`). A workflow designed in Studio cannot
define the actions a person chooses from, so a BPMN sequence flow cannot route on them.

## Scope

- The server sets the UI hint `user-task-actions` on `UserTask.ActionDefinitions`.
- `Elsa.Studio.UserTasks` adds an `IUIHintHandler` for that hint and a list editor of key and label rows, with add,
  edit, remove, and move up and down. `AddUserTasksModule` registers the handler.
- Tests on both sides and a short update of `core/docs/user-tasks.md`.

## Non-goals

- React Studio parity. React falls back to its default editor for an unknown hint until a separate change.
- Editors for the participant collections (`CandidateUsers`, `CandidateGroups`, `ExcludedUsers`) and for
  `Invitations`.
- The `Object` syntax, and labels that are expressions. `ActionDefinitions` stays Literal-only.
- Editing `metadata`. The editor keeps it as stored.
- Drag-and-drop reordering.
- Running the browser test in CI.
- Changes to the server's serialization of `Literal` expressions, to `Dictionary`, `ExpressionInput` or `InputsTab`, or
  to the server's validation of actions.

## Agreed design

Agreed on the issue before implementation.

1. **Scope.** The server hint and the Blazor editor only: no React parity and no participant collection editors
   ([comment](https://github.com/elsa-workflows/elsa-core/issues/8763#issuecomment-7656299958)).
2. **Hint name and ownership.** The hint is `user-task-actions`. The server keeps it as a local constant in
   `Elsa.UserTasks`, not in the core `InputUIHints`. The Studio handler, component and constant live in
   `Elsa.Studio.UserTasks` and are registered in `AddUserTasksModule` with `.AddUIHintHandler<...>()`
   ([comment](https://github.com/elsa-workflows/elsa-core/issues/8763#issuecomment-7656453360)).
3. **Syntax.** `DefaultSyntax` and `SupportedSyntaxes` stay `Literal`, and the handler's `UISyntax` is
   `WellKnownSyntaxNames.Literal` (same comment). Existing definitions already store `type: "Literal"`.
4. **Reading and writing.** The editor does not reuse the `DictionaryHandler` helpers or
   `UpdateValueOrLiteralExpressionAsync(string)`. It reads `expression.Value` of a `Literal` whether it is a JSON array
   or JSON text, writes a JSON array with `UpdateExpressionAsync`, writes `label` as a plain string and omits it when
   empty, and preserves `metadata`. A key of `Done` gives a warning that does not block. Reordering is kept because it
   is small (same comment).
5. **Tests.** A server round trip of an action defined by the editor's JSON and completion of a task with it, a browser
   test under `studio/test/browser`, and a short docs update. Target `main`, with `Fixes #8763`
   ([proposal](https://github.com/elsa-workflows/elsa-core/issues/8763#issuecomment-7656287642),
   [reply](https://github.com/elsa-workflows/elsa-core/issues/8763#issuecomment-7656299958)).

## Decisions added during implementation

These were not part of the agreed design. Each follows an existing rule or pattern in the repository.

1. **Reserved keys block.** The editor refuses `Timeout` and `Cancelled`, ignoring case, because the server rejects
   them when the task activates (`core/src/modules/Elsa.UserTasks/Models/UserTaskModels.cs:231-232`). Without this,
   Studio saves a workflow that fails at the task.
2. **Uniqueness ignores case.** The server compares keys with `OrdinalIgnoreCase`
   (`UserTaskModels.cs:233-234`); the dictionary editor, cited as the model, compares with `==`
   (`studio/src/modules/Elsa.Studio.UIHints/Components/Dictionary.razor.cs:129`). The editor follows the server.
3. **Reordering uses move up and move down buttons.** The array order is the order of the actions the task offers:
   `UserTask.cs:85` keeps it, and `BpmnUserTaskTests` checks it.
4. **The Studio constant and hint comparison follow `Elsa.Studio.Secrets`.** A static class in `Models`,
   `UserTaskInputUIHints.Actions`, as `SecretInputUIHints` (`studio/src/modules/Elsa.Studio.Secrets/Models/SecretModels.cs:5-7`),
   and an `OrdinalIgnoreCase` comparison in `GetSupportsUIHint`, as
   `studio/src/modules/Elsa.Studio.Secrets/Handlers/SecretPickerHandler.cs:11`.
5. **Per-item read rules.** A stored value that does not match the expected shape is shown as unreadable rather than
   partly read (see "Reading"). Nothing is dropped without the user asking, and what the editor shows is what the
   server runs.
6. **A refused edit changes nothing.** A confirmed edit that would create or worsen a key problem is reverted and
   nothing is saved (see "Editor behaviour"). The dictionary editor keeps an edited row's duplicate key in memory
   (`Dictionary.razor.cs:129-140`); this editor does not.
7. **Only the confirmed row is trimmed.** Confirming an edit trims that row's key and label. Other rows are written as
   stored, so an edit never rewrites rows the user did not touch.

## Wire format

The editor writes a `Literal` expression whose content is a JSON array of objects:

```json
{ "type": "Literal", "value": [ { "key": "approved", "label": "Approve" }, { "key": "rejected" }, { "key": "escalate", "metadata": { "level": 2 } } ] }
```

- `key`: a string, required.
- `label`: a plain string, omitted when empty. The server then uses the key (`UserTask.cs:159-168`).
- `metadata` and any other property: copied from the stored element as they are, after `key` and `label`.
- A row whose key and label the user did not change since they were read is written as stored (a copy of the stored
  element, with its own property order and shapes); only a changed row gets the form above.

### What the server stores

The server keeps the array as JSON text. It deserializes a `Literal` with `JsonElement.GetValue()`
(`core/src/modules/Elsa.Workflows.Management/Providers/DefaultExpressionDescriptorProvider.cs:34-38`), which returns
`GetRawText()` for an array (`core/src/modules/Elsa.Expressions/Extensions/JsonElementExtensions.cs:27`).
`ExpressionJsonConverter` writes that string as it is
(`core/src/modules/Elsa.Workflows.Core/Serialization/Converters/ExpressionJsonConverter.cs:63-78`), the import
serializes the root again (`core/src/modules/Elsa.Workflows.Management/Services/WorkflowDefinitionImporter.cs:77-81`),
and the GET materializes the workflow before it responds
(`core/src/modules/Elsa.Workflows.Management/Mappers/WorkflowDefinitionMapper.cs:47,171`). After a save and a reload,
Studio receives `"value": "[{\"key\":\"approved\",...}]"`.

The meaning does not change. At run time the server reads both forms the same way
(`core/src/modules/Elsa.Expressions/Helpers/ObjectConverter.cs:107-113` for an array, `:109-110` and `:163-166` for
JSON text). This change does not alter the server's serialization, and no data migrates.

### Stored forms and what the editor does with them

| Stored `expression.value` | The editor shows | After an edit |
|---|---|---|
| JSON text of an array, as saved by Studio or the API (the usual case) | the rows | Studio sends an array; the server stores and returns text with the same content |
| A JSON array: a code-first workflow read through the API, or the value still in Studio's memory after an edit | the rows | as above |
| A label in the old `Input` shape whose expression is a `Literal` string | the label text | untouched row: as stored; a changed row: `"label": "<text>"` |
| A label in the old `Input` shape with another expression type, or a non-string value | an empty label (the key is shown) | untouched row: as stored; a changed row: `label` omitted; the server already reads this case as no label (`UserTask.cs:206-210`) |
| Empty text, `null` or no value, as left by the old drop-down | the empty list | `[]` |
| Keys that are empty, repeated or reserved | the rows and an error alert | only what the user changes |
| Anything else, or an expression type other than `Literal` | the unreadable state | nothing, until the user replaces the value |

Any edit writes the whole list, but only a row the user changed (or added) moves to the plain-string label form; the other rows, including a move, are written as stored.

### Version combinations

| Studio | Server | Result |
|---|---|---|
| With the handler | With the hint | the editor |
| With the handler | Without the hint | the input keeps the `DropDown` hint; nothing changes |
| Without the handler, or a host that does not call `AddUserTasksModule` | With the hint | `DefaultUIHintService` finds no handler (`studio/src/framework/Elsa.Studio.Core/Services/DefaultUIHintService.cs:15-19`) and shows "Unsupported UI hint: user-task-actions" (`studio/src/framework/Elsa.Studio.Core/Services/UnsupportedUIHintHandler.cs:28-40`) instead of the empty drop-down. Nothing is written. |
| React Studio | With the hint | the default single-line editor (`studio/react/docs/ui-hint-editors.md:36-37`), which shows the stored JSON text. An edit there stays readable by the server and by this editor while it is valid JSON. |

The three Blazor hosts in the repository call `AddUserTasksModule`.

## Reading

`UserTaskActionsJson.TryRead` (`studio/src/modules/Elsa.Studio.UserTasks/Components/UserTaskActionsJson.cs`, new,
`internal`) returns the rows, or `false` when the stored value is not a list of actions.

By expression:

| `expression` | Result |
|---|---|
| `null`, or `Type` is `null` | the empty list |
| `Type == "Literal"` | read `Value` as below |
| any other `Type` | unreadable |

By `Literal` value. `InputsTab` converts the activity's JSON with `ConvertTo<WrappedInput>`
(`studio/src/modules/Elsa.Studio.Workflows/Components/WorkflowDefinitionEditor/Components/ActivityProperties/Tabs/InputsTab.razor.cs:190-195`),
and the client declares `Expression.Value` as `object?` (`core/src/clients/Elsa.Api.Client/Resources/Scripting/Models/Expression.cs:37`),
so the reader accepts each form it can take:

| `expression.Value` | Result |
|---|---|
| `string`, or `JsonElement` of kind `String` | empty or white space: the empty list; otherwise parsed, and read when it is an array; unreadable when it is not an array or not valid JSON |
| `JsonElement` of kind `Array`, or `JsonArray` | the items |
| `null`, or `JsonElement` of kind `Null` | the empty list |
| anything else | unreadable |

By item:

| Item | Result |
|---|---|
| not an object | the whole value is unreadable |
| a property name repeated exactly, or more than one property matching `key` (or `label`) when case is ignored | unreadable; a write would merge the variants and lose one |
| no `key` | a row with an empty key, which blocks until corrected |
| `key` a string | its text |
| `key` a number, boolean, `null`, object or array | unreadable |
| `label` a string | its text |
| `label` an object in the old `Input` shape | `expression.value` only when `expression.type` is `Literal` and the value is a string, as the server reads it (`UserTask.cs:206-207`); otherwise empty |
| `label` a number, boolean, `null` or array | empty, as the server reads it (`UserTask.cs:190-193`) |
| `metadata` or any other property | not interpreted; kept in the row's copy of the element |

`key` and `label` are matched ignoring case because serialization with default options writes `Key` and `Label`
(`core/test/unit/Elsa.UserTasks.UnitTests/UserTaskActionDefinitionJsonTests.cs:26-30`), while the workflow serializer
writes camelCase (`core/src/modules/Elsa.Common/Serialization/ConfigurableSerializer.cs:73-74`). Each row keeps a deep
copy of its element (`Source`), which is never changed.

## Writing

`UserTaskActionsJson.Write` builds a new `JsonObject` for each row: `key`, then `label` when it is not empty, then the
other properties of `Source` in their stored order, each copied with `DeepClone()`. A `JsonNode` that already has a
parent cannot be added to another object, so without the copy a second write of the same rows would throw.

The component writes:

```csharp
var expression = new Expression { Type = "Literal", Value = UserTaskActionsJson.Write(_rows) };
await EditorContext.UpdateExpressionAsync(expression);
```

`UpdateExpressionAsync` keeps the existing `WrappedInput`
(`studio/src/framework/Elsa.Studio.Core/Models/DisplayInputEditorContext.cs:136-148`), and `InputsTab` serializes
the value with `SerializeToNode` (`InputsTab.razor.cs:197-215`), so the array goes out as an array.

## Validation

`UserTaskActionsJson.Problems` lists the blocking problems of a list, each with the rows it involves:

- an empty key (empty or white space after trimming);
- a repeated key, ignoring case;
- a key of `Timeout` or `Cancelled`, ignoring case.

`UserTaskActionsJson.CanCommit(before, after, index)` is the rule for confirming an edit: it is true when every
problem that involves the edited row after the edit already involved it before. A new row had no problems before, so
it must enter with none. Positions do not change during an edit, because add, remove and move are disabled while a row
is being edited, so the rule compares by index.

A key of exactly `Done` (ordinal, after trimming, as the runtime compares outcomes in `UserTask.cs:129-130`) gives a
warning, not a problem. A completion with that action reports only the default outcomes, so a connection or a BPMN flow
cannot tell it apart from a completion without an action.

## Editor behaviour

The editor is `UserTaskActionsEditor` (`.razor` and `.razor.cs`), wrapped in `ExpressionInput` like
`studio/src/modules/Elsa.Studio.UIHints/Components/Dictionary.razor:10`, with a `MudTable` edited one row at a time.
Its texts go through `ILocalizer` with English keys, as the dictionary editor's do.

| Aspect | Behaviour |
|---|---|
| Rows | One per action: key, label, and move up, move down and remove. An empty label shows the key in a secondary colour, because that is what the task shows. |
| Add | Adds a row already in edit mode, with no label and the first key `Action{n}` (n = 1, 2, …) not in use, ignoring case. |
| Remove, move | Save at once. Move up is disabled on the first row and move down on the last. |
| During an edit | Add, remove, move, and opening another row for edit are disabled, so nothing saves a key that has not been validated. |
| Confirm an edit | Trims the row's key and label, then applies `CanCommit`. If it passes, the whole list is saved. If not, a snackbar explains why, the row returns to its value before the edit (a new row is removed) and nothing is saved. With stored keys `a` and `A`: changing only the label of `a` saves, and the alert keeps listing the duplicate; changing the key `a` to `b` saves and clears it; changing a clean row's key to `A` is refused. |
| Stored problems | When the stored list already has empty, repeated or reserved keys, the rows are shown and an error alert above the table lists each problem. Edits that fix or do not worsen them are allowed. The alert is recomputed on every save and disappears when the list is valid. |
| `Done` | A warning below the table while any key is `Done`. |
| Empty list | The note "No actions: the task offers the default Complete action." (`UserTaskModels.cs:223-225`). Removing the last row saves `[]`. |
| Read-only | When `EditorContext.IsReadOnly`, the table is read-only, every button is disabled and nothing is written. |
| Unreadable value | The table is hidden. A warning shows the stored value as text, with a "Replace with an empty list" button (disabled when read-only). Nothing is written until the button is used. |
| Reading again | The component receives parameters again on every render of `InputsTab`, for example after each activity update (`InputsTab.razor.cs:215-218`). `OnParametersSet` reads the value again only when the stored `Expression` is another instance than the one last read or written, and never while a row is being edited. |
| Syntax switched during an edit | If the stored expression stops being `Literal` (the user picks a script syntax in `ExpressionInput`), the edit in progress is dropped and the value is read again. Switching back to "Default" rebuilds the value as `Literal` JSON text (`studio/src/framework/Elsa.Studio.Shared/Components/ExpressionInput.razor.cs:189-198`), which the text path reads. |
| `Object` syntax | `ExpressionInput` renders its child content for a syntax without a Monaco language (`ExpressionInput.razor.cs:74`, `ExpressionInput.razor:24-27`), so a hand-edited `Object` expression shows this editor in the unreadable state. |
| Another activity selected during an edit | The unconfirmed edit is lost; confirmed edits are already saved. The flowchart properties panel is keyed by the selected activity (`studio/src/modules/Elsa.Studio.Workflows/Components/WorkflowDefinitionEditor/Components/WorkflowEditor.razor:99`) and the BPMN panels by draft generation (`studio/src/modules/Elsa.Studio.Workflows/DiagramDesigners/Bpmn/BpmnPerformedByPanel.razor:107`), so the editor is recreated. The dictionary editor behaves the same way. |

### Ownership and lifetime

- The handler is registered scoped by `AddUIHintHandler` (`studio/src/framework/Elsa.Studio.Core/Extensions/ServiceCollectionExtensions.cs:135-138`) and holds no state.
- The component owns its rows, the edit snapshot and the last expression it read or wrote. They live in component
  fields and end with the component; nothing is kept outside it. It has no subscriptions, timers or JS resources, so it
  has nothing to dispose.
- `MudTable` takes the commit callback as an `Action<object>`, so the commit handler is `async void`. It catches every
  exception and shows a generic snackbar, so a failed save cannot end the circuit. A failed save also puts the confirmed row back as it was (a new row is
  removed) and restores the previous expression, as for remove and move, so the editor shows what is stored. It also restores the context value and the activity
  JSON property, which `InputsTab` writes before the notification that can fail (the property is removed when there was
  none), so a later edit of another input of the same activity cannot save the failed actions. Replace goes through the
  same path. While a save is in flight (`_saving`), add, move, remove, edit and replace are disabled and their handlers
  ignore re-entry, so an older failing undo cannot corrupt newer state.

### Public API

New public types: `UserTaskInputUIHints`, `UserTaskActionsHandler` and the `UserTaskActionsEditor` component. The
handler is public like `SecretPickerHandler`. The component is public because Razor generates a public class; an
`internal partial` code-behind does not compile (CS0262). The reader, writer and validation (`UserTaskActionsJson`,
`UserTaskActionRow`, `UserTaskActionProblem`) are `internal`, visible to `Elsa.Studio.UserTasks.Tests` through
`InternalsVisibleTo`. The server constant is `private` and adds no public API.

## Where the agreed design and the code differ

1. **`new Expression("Literal", array)` does not compile.** The client's constructor is `Expression(string type,
   string? value)` (`Expression.cs:23`). The editor sets `Value`, which is `object?`, with an object initializer. The
   intent is unchanged.
2. **The value is an array only until the server stores it.** The agreed design expects `expression.value` to stay a
   JSON array. Studio sends an array, but the server stores and returns it as JSON text (see "What the server stores").
   The editor reads both forms, and the tests compare meaning, not form.
3. **Order matters.** The agreed design notes that execution does not depend on order. The array order is the order in
   which the task offers its actions (`UserTask.cs:85`), which is why reordering is kept.
4. **Key rules.** The agreed design names a required and unique key and the `Done` warning. The server also reserves
   `Timeout` and `Cancelled` and compares keys ignoring case; the editor follows the server (decisions 1 and 2 above).
5. **The `Elsa.Studio.WorkflowContexts` pattern.** That module is in `extensions/src/workflows/`, not
   `studio/src/modules/`, and writes its hint as a literal compared with `==`. The editor follows `Elsa.Studio.Secrets`
   (decision 4 above).
6. **`Elsa.Studio.UserTasks.Tests` has no bUnit.** True for that project, but bUnit is pinned centrally
   (`studio/src/Directory.Packages.props:27`) and used by other Studio test projects. The project gains the reference
   and component tests, in addition to the browser test.
7. **The docs said labels may be expressions** (`core/docs/user-tasks.md:30`). Since #8787 that holds only for
   code-first workflows. The docs are corrected.
