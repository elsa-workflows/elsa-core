# User task actions editor

A Blazor Studio editor for the `ActionDefinitions` input of the `UserTask` activity
([#8763](https://github.com/elsa-workflows/elsa-core/issues/8763)). The server sets the UI hint `user-task-actions` on
`UserTask.ActionDefinitions`; `Elsa.Studio.UserTasks` registers a handler for that hint (`UserTaskActionsHandler`) that
renders `UserTaskActionsEditor`, a table of key and label rows with add, edit, remove and move up and down. The user
facing description is in `core/docs/user-tasks.md`.

## Problem

`ActionDefinitions` had no UI hint. Its type is a collection, so the activity describer fell back to the drop-down
editor, which has no options for it. A workflow designed in Studio could not define the actions a person chooses from,
so a BPMN sequence flow could not route on them. The same input editors render in the flowchart designer and in the
BPMN "Performed by" panel.

## Wire format

The input is a `Literal` expression. The editor writes it as a JSON array of `{ key, label?, metadata? }`. After a save
Core returns the same content as a JSON string, so `UserTaskActionsJson.TryRead` accepts both: an array (`JsonElement`
or `JsonNode`) and text that parses to an array. Null and blank text are the empty list.

Reading never throws. Anything that is not a list of actions (another syntax, not an array, invalid text, an item that
is not an object, a key that is not a string, a repeated property name anywhere in the value, including inside a legacy
label) is unreadable: the editor shows the stored text with a warning and writes nothing until the user chooses
"Replace with an empty list".

Writing keeps what it does not edit. A row whose key and label are as they were read is written as stored, so a legacy
label object, `metadata` of any type and unknown properties survive load, save, reload and save. A row the editor
changed is written as `key`, `label` (only when not empty), then the other stored properties. A legacy label written as
`{ expression: { type: "Literal", value } }` is read as its string value. The editor does not edit `metadata`.

## Key rules

The server (`UserTaskDefinitionSnapshot.Normalize`) requires a key per action, unique ignoring case, and reserves
`Timeout` and `Cancelled` (also ignoring case). The editor trims keys and checks the same.

- **Commit rule.** When the key of a row changed, or the row is new, confirming is refused with a message if the new
  trimmed key is empty, repeated ignoring case among the other rows, or reserved. The row is put back (a new row is
  dropped) and nothing is written. A label-only edit is always allowed.
- **Stored problems.** Empty, repeated or reserved keys that were already stored are listed in an error alert when the
  value is loaded. They do not block edits that do not change the key, and move and remove stay possible, so a stored
  invalid list can still be written back.
- **`Done`.** A key `Done` (ordinal) is allowed but warned about: it cannot be told apart from completing the task
  without an action, which also uses the default outcome `Done`.

## Behaviour

- Add, remove and move write the whole list at once. Editing a row writes when the row is confirmed. While a row is
  being edited, add, remove and move are disabled; read-only disables everything.
- The editor reads the value again only when the parent hands it another expression, and never in the middle of an edit.
  Switching to a script syntax during an edit drops the edit.
- A new row starts with the first free key `Action{n}`.
- **Save failure.** Saving goes through `InputsTab`, which writes the value to the activity before it notifies the
  designer, and that call can fail. The editor does not roll anything back: the screen, the editor context and the
  activity agree. It shows the snackbar "The action could not be saved. Try again." without technical detail, and the
  exception never leaves an event handler (`OnRowEditCommit` is `async void` because the table's callback is an
  `Action`).

## Non-goals

- React Studio parity: React keeps its default editor for the unknown hint until a separate change.
- Editors for the participant collections (`CandidateUsers`, `CandidateGroups`, `ExcludedUsers`) and for `Invitations`.
- The `Object` syntax and labels that are expressions; `ActionDefinitions` stays Literal-only.
- Drag-and-drop reordering, and running the browser test (`studio/test/browser/UserTaskActions`) in CI.
- Changes to the server's serialization of `Literal` expressions or to its validation of actions.

## Tests

- `UserTaskActionsJsonTests`: read shapes, repeated property names, round-trip of untouched rows, the key rule.
- `UserTaskActionsEditorTests` (bUnit): rendering, commit rule, parent re-render, syntax switch, failing save.
- `UserTaskActionsHandlerTests`: hint, syntax and registration.
- Core: `UserTaskActionDefinitionJsonTests` and `BpmnUserTaskTests` cover both stored forms on the server side.
- Browser: `studio/test/browser/UserTaskActions` runs against local hosts and needs admin credentials in the environment.
