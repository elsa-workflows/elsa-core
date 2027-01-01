# Current imported-source test impact

Program #8194; release-unit proof #8260. The inventory-pinned selector in
[`package_closure.py`](../../scripts/integration-program/package_closure.py) describes the earlier two-repository snapshot. It cannot certify which tests depend on the current history-import commit. This selector restores the actual imported `Elsa.sln` and reads every solution project's evaluated `project.assets.json`, including transitive project references outside the solution. Restored `Microsoft.NET.Test.Sdk` projects are candidates, and the selector includes them only when MSBuild evaluates `IsTestProject=true` for every restored framework. This excludes worker helpers that inherit test packages but are not runnable test projects, while relocated Studio tests remain eligible when affected.

Run on a clean, exact checkout:

```sh
PYTHONDONTWRITEBYTECODE=1 python3 scripts/integration-program/current_import_impact.py \
  --expected-head "$(git rev-parse HEAD)" \
  --output /tmp/current-import-impact.json
```

The script restores the solution with source references, rejects missing or escaping project inputs, and records the source commit, project/asset/build-configuration hashes, test/TFM selections and working-tree state. A dirty checkout produces a diagnostic receipt but exits nonzero. The read-only [CI workflow](../../.github/workflows/pr.yml) checks out the PR head, runs selector policy tests, then uploads this receipt. It has no package-push step or publishing credential.

For a change to `src/extensions/communication/Elsa.Slack/Elsa.Slack.csproj`, the selected tests must match the mapped `Elsa.Slack` release-unit manifest exactly. A change to shared `src/modules/Elsa/Elsa.csproj` must include the Slack test and select more test/TFM nodes. Both scenarios keep the package-to-pack list at the single declared `Elsa.Slack` release unit; that list is **not** a Core package release plan. `Elsa.Mqtt` remains an unchanged package control.

With `--base <revision>`, the receipt also has a `changedSource` scenario. It takes the files that changed since the merge base with that revision, finds the project that owns each file, and selects every test project that depends on one of those projects, or is one of them. This covers modules such as `Elsa.Http`, whose unit tests do not depend on `Elsa.csproj`. Changed files outside every restored project are listed in `changedFilesWithoutProject`.

Every test project is selected, and `allTestsReason` says why, when the affected projects cannot be known: the base is empty, cannot be resolved, or has the checked-out commit as its merge base (a run on the default branch itself), or the changes are ones for which the PR checks also build everything. Those rules are shared with [`select_affected_projects.py`](../../scripts/ci/select_affected_projects.py): a workflow or shared build file changed, including package versions, or a file was deleted or renamed.

The manual `run-affected-tests` job compares with the default branch and runs these tests together with the shared-Core tests.

The restored graph currently represents first-party Elsa references as project references. The selector rejects package-type dependencies named `Elsa` or `Elsa.*` except for the known external `Elsa.Platform.PackageManifest.Generator`; it does not infer package-to-source project edges. If another Elsa package-only dependency appears, selection fails until its source mapping is reviewed and represented.

This receipt is **selection evidence only**. It does not execute the selected tests, establish that runtime service effects are absent, certify package compatibility, or authorize any package/feed publication. Run the selected current-source tests and inspect their actual TRX/skips before accepting the dependency-closure gate. The history import and one-publisher handoff remain separate gates.
