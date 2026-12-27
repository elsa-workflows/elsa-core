# User task actions browser test

A black-box Playwright test for the `user-task-actions` editor of the `UserTask`
activity (`ActionDefinitions`) in the Blazor Studio flowchart designer. The suite
starts nothing and uses no fake backend: run a Modular Core host and the Server
Studio host first, then point the suite at them.

What the test does:

1. Creates a workflow with one `UserTask` through the Core API.
2. Signs in to Studio, opens the workflow in the flowchart designer and selects the activity.
3. Adds two actions (`rejected` without a label, `approved` labelled `Approve`), then moves `approved` up.
4. Reads the saved definition through the Core API and compares it with
   `[{ "key": "approved", "label": "Approve" }, { "key": "rejected" }]`. Core keeps a
   `Literal` as its JSON text, so the value may come back as a string or as an array; the
   test parses it and compares the meaning, and checks that the expression type is `Literal`.
5. Deletes the workflow.

Only the flowchart designer is covered. The BPMN "Performed by" panel renders the same
input editors and is covered by the server-side tests and by a manual check.

## Baseline

The test **fails** with Core `main` and Studio `main`: the hint does not exist there, so the
input falls back to the empty drop-down and the `user-task-actions-add` element never
appears. It **passes** with Core and Studio both built from the branch that adds the editor.
Do not mix the two: a Core with the hint and a Studio without the handler shows an
"Unsupported UI hint" alert instead.

## Host topology

Run each host in its own terminal, from the repository root, after the Node build of the
Studio browser bundles that `CONTRIBUTING.md` describes. The Modular Core host needs the
`UserTasksFeature` and `SqliteUserTasksPersistenceShellFeature` shell features, which
`core/src/apps/Elsa.ModularServer.Web/Program.cs` enables. Use a development database you
can throw away.

```bash
dotnet run --project core/src/apps/Elsa.ModularServer.Web/Elsa.ModularServer.Web.csproj --launch-profile https
dotnet run --project studio/src/hosts/Elsa.Studio.Host.Server/Elsa.Studio.Host.Server.csproj --framework net10.0 --launch-profile https
```

The launch profiles give Core `https://localhost:7294/elsa/api` and Studio
`https://localhost:7113`, which is what the Studio host's `appsettings.json` already expects.

## Run

Provide the administrator credentials through an operator-controlled secret channel. Do not
put them in shell history, committed files, test titles or CI logs. The account needs access
to workflow definitions on Core. Only local development URLs are accepted.

```bash
cd studio/test/browser/UserTaskActions
npm ci
npx playwright install chromium

# Inject these values from the local secret manager or an interactive shell:
# USER_TASK_E2E_STUDIO_URL     e.g. https://localhost:7113
# USER_TASK_E2E_BACKEND_URL    e.g. https://localhost:7294/elsa/api
# USER_TASK_E2E_ADMIN_USERNAME, USER_TASK_E2E_ADMIN_PASSWORD
npm test
```

Without those variables the test is skipped. `npm run typecheck` type-checks the suite.

## CI

This suite is local only. The `studio-clientlibs` job runs the `DesignerHover` and
`BpmnDesigner` suites, none of which starts a Core or a Studio host, and no path filter in
`scripts/ci/pr-paths.json` covers this directory. Running it in CI would need both hosts on
the runner and changes to `pr.yml` and `pr-paths.json`.
