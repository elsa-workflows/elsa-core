# Package and coverage publication gates

nuget.org for pin-driven Elsa 3 versions publishes only from `workflow_dispatch` on `main`, and only after a published, non-draft, **non-prerelease** GitHub Release already exists for that version whose tag commit equals the pin `source_sha`. That check (`require_published_release`) runs before the `nuget-org` environment. A dispatch with no such GitHub Release, a draft, a prerelease GitHub Release, a tag on the wrong commit, or a version that is not yet on Feedz fails closed and does not publish. `publish_nuget` on this workflow is rejected by the selection check. Feedz remains a pre-release QA feed via dispatch. Pin-driven versions publish the already-built pinned candidate bytes (no rebuild).

A GitHub `release` event runs the **tagged commit's** `packages.yml`, not `main`'s. Existing 3.11.0 / 3.11.1 / 3.10.3 release runs used the tag commits. The 3.11.3 pin source (`7ad0faad` on `release/3.11.0`) does not contain this workflow. Do not backport `packages.yml` to release branches, and do not tag `main`.

A pin-driven Elsa 3 release uses this order:

1. Feedz and QA via `workflow_dispatch` (`promote_candidate_version` on `main`, `promote_target` `feedz` or `all`).
2. Tag and GitHub Release (human; `packages.yml` does not create them).
3. nuget.org via `workflow_dispatch` on `main` (`promote_target` `nuget`) after that GitHub Release exists, the tag commit equals the pin `source_sha`, and Elsa `VERSION` is on Feedz. `all` is Feedz QA only.

The four dispatch-gated jobs plus the candidate-promotion jobs described [below](#candidate-promotion):

- `publish_preview_feedz` publishes the run's packages to Feedz. Dispatch from a branch for a preview build (`<base_version>-preview.<run number>`), or from a 3.10.x prerelease tag. Stable 3.10.x Feedz is owned only by the candidate-promotion mode (`promote_candidate_version`).
- `publish_nuget` is the rebuild publisher. On **this** workflow it is rejected by the selection check. Older tags and `release/*` branches still run that ref's `packages.yml`. `nuget-org` environment approval is not the remaining control for `publish_nuget` on `refs/tags/3.10.1`–`3.10.3` or `release/3.10.0`, which has no environment. Controls that do apply: nuget.org Trusted Publishing for `packages.yml` is bound to the `nuget-org` environment, and the unused repo-level `NUGET_API_KEY` secret (none of the checked refs read it; it can be removed). This change does not modify those refs. Pin-driven versions use `publish_candidate_nuget` instead. 3.11 never rebuilds. nuget.org exclusions come from the reviewed pin, not from `exclude_ids` on dispatch.
- `publish_npm` publishes `@elsa-workflows/elsa-studio-wasm` and `@elsa-workflows/elsa-studio-wasm-react` to Feedz. `build_npm` builds the pair without credentials. Dispatch from a release-version tag. Feedz npm is live for 3.10.x prerelease tags. The npmjs.com upload is not in this job until trusted publishing is confirmed for `elsa-workflows/elsa-core` (#8725). Stable 3.10.x is rejected in the selection check and also fail-closed in the job. The pair builder accepts 3.8–3.10 versions only, so a 3.11+ tag fails that check.
- `deploy_coverage` deploys the coverage report to GitHub Pages. Dispatch from `main` or `release/3.6.1`, the refs whose coverage run uploads a Pages artifact.

A `3.10.0` tag `release` event packs through `prepare_consolidated_release_candidate.py` instead of Core-only `Compile+Pack`, then runs the 231-ID guard. The inventory baseline is per branch: `consolidated-candidate-inventory-baseline.json` on `main` is main's evaluation. `release/3.10.0` must regenerate it from that branch; the two inventories are not the same. A dry-run of the Core-only path on `release/3.10.0` @ `ca7ac4ff` produced 109 IDs.

A tag dispatch accepts only release-version tags matching `^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?$`, such as `3.8.4`, `3.8.0-rc2` or `3.10.0`. Tags such as `v3.10.0` or `test-1` are rejected whatever the options, and so is a 3.10 release spelled without the literal `3.10.` prefix (for example `03.10.0`). The tagged commit must also be contained in `main` or a `release/*` branch; the build checks this before packing. `3.10.1` and later reach Feedz only through candidate promotion (`promote_candidate_version` on `main`) and nuget.org only through a later main dispatch after the matching GitHub Release exists, which needs a reviewed pin entry on `main`.

Each option defaults to `false`. An authorized operator should set only the option approved for that run; the workflow run records the selected ref and inputs. Package publication and coverage deployment remain separate decisions. Builds and uploaded package artifacts remain available without opting in when their event already uploads them; a manual dispatch uploads package artifacts only when a publisher option is selected.

## Trigger to publication matrix

| Trigger and ref | Selected options | Package build | Feedz | NuGet.org | Coverage to Pages |
|---|---|---|---|---|---|
| Push to `main` or `release/*` | none (inputs exist only on dispatch) | yes; artifact uploaded | no | no | no |
| GitHub Release published (this workflow) | none | yes if the tagged commit contains this file; artifact uploaded | no | no (release events do not publish nuget.org from this file) | no |
| Dispatch from `main` | `promote_candidate_version` + `nuget`, matching published stable GitHub Release, tag commit == pin `source_sha`, version on Feedz | no | no | pinned candidate | no |
| Dispatch from `main` | `promote_candidate_version` + `nuget`, no GitHub Release / draft / prerelease / wrong tag commit / not on Feedz | no | no | no (fail closed before `nuget-org`) | no |
| Dispatch from any branch or release tag | none | yes; no artifact | no | no | no |
| Dispatch from a branch | `publish_preview_feedz` | yes | preview version | no | no |
| Dispatch from any ref | `publish_nuget` | rejected | no | no | no |
| Dispatch from a 3.10.x prerelease tag | `publish_preview_feedz` | yes, at the tag version | tag version | no | no |
| Dispatch from a stable 3.10.x tag | `publish_preview_feedz` | rejected | no | no | no |
| Dispatch from `main` | `promote_candidate_version` + `feedz` or `all` | no | pinned candidate | no | no |
| Dispatch from `main` or `release/3.6.1` | `deploy_coverage` | yes | no | no | deployed |
| Dispatch from a 3.10.x prerelease tag | `publish_npm` | yes, at the tag version | Feedz npm | no | no |
| Dispatch from a stable 3.10.x tag | `publish_npm` | rejected | no | no | no |
| Dispatch from a 3.11+ tag | `publish_npm` | pair version check fails | no | no | no |
| Dispatch from a release tag other than 3.10.x | `publish_preview_feedz` | rejected | no | no | no |
| Dispatch from any other branch, or any tag | `deploy_coverage` | rejected | no | no | no |
| Dispatch from a tag that is not a release version | any, including none | rejected | no | no | no |

Compatible options can be combined in one run. The `Validate publication selection` job runs the selection check (`scripts/validate_packages_publication_selection.py`) on every manual dispatch. If any selected option does not fit the ref, the check fails and the whole run is rejected: the package build and every publisher and deployment job are skipped, including the options that would have been valid on their own. A pin-driven dispatch (`promote_candidate_version` or `verify_release_evidence_version`) skips the long test and build jobs, including a nuget.org dispatch that later fails closed at `require_published_release`. Check the selected job's result, not just the build result, before reporting publication or deployment complete.

### Prerelease policy

Pin-driven nuget.org publication requires a **stable** GitHub Release: `draft` and `prerelease` must both be false. A GitHub prerelease (RC or preview) must not publish to nuget.org through this gate. Previews publish to Feedz only. `3.10.x` prerelease tags may still publish to Feedz via `publish_preview_feedz`. That is the established Feedz QA path; it is not a nuget.org path. Pin-driven promotion versions are stable `3.10.x` / `3.11.x` (plus recovered legacy pins); there is no pin-driven nuget.org path for a prerelease GitHub Release.

## Activation and rollback

For Feedz, coverage, npm, or pin-driven nuget.org, after the relevant approval, use **Actions → Packages → Run workflow**. The **Use workflow from** picker lists both branches and tags. Select `main` for pin-driven promotion so this workflow file runs. The workflow-dispatch CLI or REST API works too, for example `gh workflow run packages.yml --ref main -f promote_candidate_version=3.11.3 -f promote_target=feedz`. After Feedz QA and a published stable GitHub Release whose tag commit equals the pin `source_sha`, dispatch again from `main` with `promote_target=nuget`. `promote_target=all` is Feedz QA only and cannot publish nuget.org. Do not set `publish_nuget=true`: that input is rejected on this workflow. Environment `nuget-org` still requires approval. Review the run ref, inputs, produced package artifacts, and job result before treating the operation as complete.

`workflow_dispatch` on an older tag or `release/*` branch still runs **that ref's** `packages.yml`. `nuget-org` environment approval is not the remaining control for `publish_nuget` on `refs/tags/3.10.1`–`3.10.3` or `release/3.10.0`, which has no environment. Controls that do apply: nuget.org Trusted Publishing for `packages.yml` is bound to the `nuget-org` environment, and the unused repo-level `NUGET_API_KEY` secret (none of the checked refs read it; it can be removed). This change does not modify those refs. Do not dispatch nuget.org from those refs for pin-driven versions.

To cancel an opt-in before the job starts, cancel that workflow run. Once packages are pushed or Pages is deployed, this gate cannot undo that external effect: follow the feed's package correction policy or redeploy the previous accepted coverage revision. If a pin-driven nuget.org publish fails after `require_published_release` has passed, re-dispatch the same `promote_candidate_version` from `main` with `promote_target=nuget`. That run still publishes the already-built pinned bytes; it does not rebuild. nuget.org rejects already-published package versions, so a retry continues the remaining IDs. To restore the former automatic behavior in code, revert the gate changes as a separately reviewed change; doing so restores publication/deployment on matching events and should occur only after the publisher/deployment boundary is intentionally reopened.

## Local validation

The workflow validator parses the workflow with PyYAML (`python3 -m pip install PyYAML`). Run:

```sh
actionlint -shellcheck '' .github/workflows/packages.yml .github/workflows/pr.yml
python3 scripts/validate_packages_workflow_gates.py
python3 -m unittest discover -s scripts -p 'test_validate_packages_*.py'
```

The validator parses `packages.yml` and fails in these cases:

- Any job other than the four gated jobs references a Feedz or NuGet secret, the whole `secrets` context, `NuGet/login`, `actions/deploy-pages`, `dotnet nuget push`, the `push-nuget-packages` action, `npm publish`, `id-token: write`, an `environment`, or reusable-workflow secrets. The same applies to workflow-level settings.
- A Feedz/npm/coverage job does not need `validate_publication_selection`, or its `if:` does not require both a `workflow_dispatch` event and its own input as top-level conditions.
- A rebuild `publish_nuget` job can start without a validated `workflow_dispatch` opt-in, or pin-driven nuget.org can reach `nuget-org` without `require_published_release` succeeding.
- A gated job's `if:` calls a status function that would let it run after a failed selection check.
- The coverage allowlist differs from the selection check, or includes a ref for which no Pages artifact is uploaded.
- A boolean input does not default to `false`.
- The selection job does not run the selection check with the dispatched ref and inputs, or can continue on error.
- The selection check accepts a tag that is not a release version.
- `publish_preview_feedz` accepts a stable `3.10.x` tag, or the selection check accepts Feedz for `3.10.0` / `3.10.1`.
- `publish_nuget` does not retrieve the pinned candidate, stage it, and run the ID-set guard before NuGet login, those steps can continue on error, or the stage+guard `run:` is not exactly those two commands on separate lines.
- A candidate-promotion job breaks its contract (see [Candidate promotion](#candidate-promotion)): the pin is not validated first, retrieval has an environment or secret, a publisher does not re-verify with the three token variables blanked, the guard step's `run:` is not exactly `set -euo pipefail`, the ID-set command and the pinned count on separate lines, any step has an `if:`, a job names a version, an action is not pinned to a commit, or a tag is created. A guard `shell:` or `defaults.run.shell` is rejected.
- `Compile+Pack` still runs on a `3.10.0` GitHub Release pack, or `packages.yml` packs `ConsolidatedReleaseCandidate` / builds Studio ClientLibs instead of calling `prepare_consolidated_release_candidate.py`.
- `publish_npm` is missing, builds the pair itself, is not fail-closed on a stable 3.10.x tag, publishes to npmjs.com, or `validate_packages_id_set.txt` is not exactly 231 IDs.
- `build_npm` is missing, does not pin `setup-dotnet` to `10.0.300` at the `studio-npm-pair.yml` SHA, or `publish_npm` does not publish `@elsa-workflows/elsa-studio-wasm` before `@elsa-workflows/elsa-studio-wasm-react`, confirm WASM availability, or has no dist-tag / already-published handling.

The tests mutate copies of the real workflow to confirm each of these cases is rejected. They also check every accepted and rejected dispatch selection.
The nonpublishing `Validate package publication gates` workflow installs a hash-pinned PyYAML and runs the validator and tests on relevant PRs and main-branch changes.

## Candidate promotion

`packages.yml` can install an already-built, unpublished consolidated candidate instead of building one. Dispatch it from `main` with the `promote_candidate_version` input (for example `3.10.1`) and every publication switch left off; the unit tests skip, nothing is built, and no tag is created. `require_main_dispatch` asserts the dispatch is on `main`. Pin-driven jobs check out `github.sha` (this run's commit, not a moving `main` tip, and not a job-output SHA that CodeQL treats as an untrusted checkout). `promote_target` `feedz` or `all` publishes Feedz QA only. After Feedz QA, a human creates the tag and GitHub Release. Then dispatch from `main` again with `promote_target` `nuget`. `require_published_release` (no `nuget-org` environment; GitHub API reads use `github.token`) fails closed unless a published stable GitHub Release exists, the tag commit equals the pin `source_sha`, and Elsa `VERSION` is already on Feedz.

The versions live only in [`.github/release-pins/consolidated.json`](../../../.github/release-pins/consolidated.json): data, one entry per version, with `run_id`, `artifact_id`, `source_sha`, `archive_sha256`, `manifest_sha256`, `feedz_count`, `nuget_count`, `exclude_ids` and `ancestry_branch`. An optional boolean `predates_index_attestation` may appear on a pin for a candidate prepared before this evidence work (#9317). The field is frozen: it is set only in the PR that adds that pin, and it is never flipped on an existing attested pin. Recovered pre-3.10 pins use `legacy_release_artifact` instead and must not set the flag. The same steps run for every version, so adding one means a reviewed JSON entry and no workflow change. The rejected 3.10.0 run, artifact and source stay hard-coded as a denylist in `scripts/verify_consolidated_candidate.py`, never in the pin file.

1. `validate_candidate_pin` fails before any download on an unknown version or a missing or malformed field.
2. `retrieve_candidate` (read-only token, no environment, no secrets) checks the repository, `refs/heads/main` and run attempt 1; rejects the denylisted and any non-pinned run or artifact; requires the run, artifact and manifest sources to equal `source_sha`; requires `ancestry_branch...source_sha` to be `behind` or `identical`; and checks both hashes.
3. `require_published_release` (no environment; `GH_TOKEN` is `github.token`) confirms the published stable GitHub Release, tag commit, and Feedz QA before `nuget-org`.
4. `publish_candidate_feedz` (environment `feedz-publish`, secret `ELSA_CONSOLIDATED_FEEDZ_PUBLISH_KEY`) and `publish_candidate_nuget` (environment `nuget-org`, `NuGet/login` with `NUGET_USER`, `exclude_ids` from the pin; only after `require_published_release`) re-verify tokenless (`GITHUB_TOKEN`, `GH_TOKEN` and `ACTIONS_READ_TOKEN` blank) including every per-package seal hash, run `validate_packages_id_set.py`, assert the pinned count, and only then reach the key or login. Every pin-driven job checks out `github.sha`.

The nuget.org Trusted Publishing policy is keyed on the workflow file name, so it must name `packages.yml`.

### Verify a release package and its SBOM

New consolidated candidates include CycloneDX 1.6 JSON per NuGet package and target framework. The producer signs the candidate index after its clean consumer checks. Each inventory records exact producer-resolved NuGet components, packed dependency ranges, shared frameworks, and the hashes of files shipped in the package. A packed source map or byte-identical esbuild replay identifies modules shipped inside a Studio browser asset. CLR resource hashes identify the Lodash, Lodash FP and Moment bundles in the expressions package. For React Studio 3.11, a Vite output hook records the included modules and imports, and the verifier matches each browser asset to its named CLR resource, including startup manifests and notices. Stylesheet imports and the Vite/Rolldown runtime are identified from the producing build. Target-specific PackageDownload inputs are marked as build inputs. Components used only by the producer carry excluded scope. A browser bundle also has an npm CycloneDX build-input inventory where the project uses a ClientLib. Build inputs include development tools and modules removed by bundling. The application that consumes Elsa resolves its own dependency graph.

After `publish_candidate_nuget` succeeds on a main dispatch (Feedz may have been skipped in that run), or when Packages is dispatched from main with `verify_release_evidence_version`, **release evidence** jobs in `packages.yml` check the reviewed pin and the release tag. They verify the original candidate attestation (producer signed on `refs/heads/main`) and read every selected download from Feedz and nuget.org. The release-index attestation is also produced from a main dispatch and is verified against `refs/heads/main` only. Feedz must return candidate bytes. The nuget.org copy must pass NuGet's repository-signature verification against its advertised certificate, match the candidate's signed-content hash, and carry the same files except for the repository signature. Symbol archive hashes describe the producer's matching symbol packages. The release index also identifies the product and tooling commits, producer run and attempt, and candidate pin. Recover a missing attachment later with a `verify_release_evidence_version` dispatch from main. The admit step skips evidence when the pin has no index attestation (`legacy_release_artifact`, or `predates_index_attestation`). The same dispatch against such a pin fails with a clear message; those pins cannot be re-verified.

Download `nuget-release-index.json` and `nuget-sboms.zip` from the GitHub Release and the desired `.nupkg` from its registry. From a trusted Core checkout, run the verifier with your actual version, feed, target framework and filenames.

```sh
python3 scripts/nuget_release_evidence.py verify \
  --version "$VERSION" --identifier Elsa --framework net10.0 --feed nuget \
  --package "Elsa.$VERSION.nupkg" \
  --index-file nuget-release-index.json --bundle nuget-sboms.zip
```

The verifier uses an authenticated GitHub CLI with read access to public attestations. It checks both workflow identities, the producer tooling commit, the selected registry bytes and the selected BOM. A NuGet signature can also be checked locally with `dotnet nuget verify --all`. The public release assets and GitHub attestations survive expiry of temporary Actions artifacts.

For recovery, dispatch **Packages** from main with `verify_release_evidence_version` set to the published version (for example `3.12.0`) while its pinned candidate is still available. Leave every publish and promotion input off. Only the evidence jobs run: they read both feeds, reuse the same candidate, and attach only missing assets. A differing uploaded release asset stops attachment. A zero-byte GitHub upload placeholder in the documented starter state is rechecked by asset ID and removed before retry. Both files are checked for conflicts first. Pins flagged `predates_index_attestation` and recovered `legacy_release_artifact` pins cannot be re-verified: they have no producer index attestation, and the candidate archive has no `release-evidence/candidate-index.json` to attach. Candidates sealed before this feature retain their original identities and cannot acquire build-time SBOMs through this workflow.


A temporary candidate-signing failure leaves the original successful build, archive and attempt available for recovery. Promotion of a pin that has an index attestation (not `legacy_release_artifact` and not `predates_index_attestation`) requires the exact index's producer attestation in the read-only retrieval job. A non-exempt pin whose archive is missing `release-evidence/candidate-index.json` fails retrieve and assemble with a named error. To retry signing, find `attest_candidate` in `gh run view "$RUN_ID" --json jobs --jq '.jobs[] | {name,databaseId}'` and run `gh run rerun "$RUN_ID" --job "$JOB_DATABASE_ID"`. The signing job consumes the original archive index digest from the checkout-free retrieval job. The pin verifier still requires the original attempt-1 run, artifact, seal and source.
