# Elsa release runbook

Read this once at the start of a release. Codex operates the procedure; the user supplies a version and optional exceptions. Scripts handle repeatable checks and state, while Codex performs source review, follows repository build instructions, and uses connected social tools. No script assumes it can author release notes or call a connector available only to the agent.

## Scope: core-only releases

Studio, Extensions and Apps are folded into `elsa-core`; a release is one `elsa-core` tag, one GitHub release and one set of notes. `Elsa.Templates` (its own repository) is the only separate package stage. `elsa-studio`, `elsa-extensions` and `elsa-apps` are off limits: never push, dispatch, comment, clone or read secrets from them, and skip every step below that names them. This runbook is being converted in stages. Sections that still describe the retired four-repository train say so, and no command in them should be run against a folded repository.

What `elsa-core` actually does today (check `origin/main` before relying on it):

- `.github/workflows/packages.yml` builds and uploads packages on pushes to `main` and `release/*`. A GitHub `release` event runs the tagged commit's `packages.yml`, not `main`'s, so it cannot publish pin-driven nuget.org. nuget.org for pinned candidates is `workflow_dispatch` on `main` after a published stable GitHub Release exists, the tag commit equals the pin `source_sha`, and Elsa `VERSION` is on Feedz (`require_published_release`, then `nuget-org`). Feedz is an approved `workflow_dispatch`: `publish_preview_feedz` (from a branch or a `3.10.x` prerelease tag) or `promote_candidate_version` on `main` (`promote_target` `feedz` or `all`; `all` is Feedz only). After Feedz QA, create the tag and GitHub Release; then dispatch nuget.org from `main` with `promote_target` `nuget`. `workflow_dispatch` on an older tag or `release/*` branch still runs that ref's old `packages.yml`. `nuget-org` environment approval is not the remaining control for `publish_nuget` on `refs/tags/3.10.1`–`3.10.3` or `release/3.10.0`, which has no environment. Controls that do apply: nuget.org Trusted Publishing for `packages.yml` is bound to the `nuget-org` environment, and the unused repo-level `NUGET_API_KEY` secret (none of the checked refs read it; it can be removed). This change does not modify those refs. If a nuget.org publish fails after that gate, re-dispatch `promote_target` `nuget` from `main` (same pinned bytes, no rebuild).
- The historic 3.10.0 tag path uses the fixed original candidate envelope. For a new supported stable candidate, follow the producer and version-keyed pin procedure and promote through `packages.yml` on `main`. Promotion verifies the producer and artifacts before publishing and uses those exact bytes.
- The [local Studio npm pair proof](../../../../docs/integration-program/studio-npm-pair.md) builds and consumes both archives. `packages.yml` `publish_npm` publishes `@elsa-workflows/elsa-studio-wasm` and `@elsa-workflows/elsa-studio-wasm-react` to Feedz from a 3.10.x prerelease tag. The npmjs.com upload is not in this job until trusted publishing is confirmed for `elsa-workflows/elsa-core`. Stable `3.10.x` stays fail-closed until the 231-ID nuget.org promote guard can pass. The pair builder accepts 3.8–3.10 versions only.
- `docker-publish.yml` publishes the three Community images. `studio-react-release.yml` coordinates the React Preview image and npm packages.

## 1. Resolve the plan and preflight the Core and Templates repositories

Helpers require Python 3.10+ on macOS/Linux, Git, GitHub CLI, and the SDKs required by the source repositories. They use the Python standard library.

Use [elsa-profile.json](elsa-profile.json) only for the Core and Templates stages, feeds, post-release website/documentation targets and announcement destinations. It is the retired four-repository 3.8/3.9 maintenance profile: its `studio` and `extensions` repositories and its `container_release` section (`elsa-apps`) are retired and must not be run. It includes the package stage `Elsa.Templates`, whose source and embedded-reference policy is intentionally separate from the Core release branch. Read [post-release site guidance](post-release-sites.md) for the content audit and receipt workflow. A custom `--profile` can change these for another environment; do not put credentials in it. Discover repository paths from the workspace/saved projects and verify each GitHub remote. Do not assume the user's saved checkouts are up to date.

Default Core release branch is `release/<base-version>`, or freshly fetched `origin/main` for a line that has not branched. Templates stable releases use freshly fetched `origin/main` because its documented `main` policy targets the latest stable Elsa release; Templates RC/preview releases use `origin/release/<base-version>` unless an explicit source is supplied. Fetch and inspect Core and Templates before publishing Core. An explicit source such as `core=3.10.0-rc1` or `templates=origin/3.10.0-preview.2` overrides only that source. An absent branch or conflicting version needs a concrete source decision; the helper must not fall back to `HEAD`, silently publish a preview from Templates `main`, or manufacture a branch from an unrelated release line.

If the Templates prerelease branch does not exist, record a freshly fetched `main` SHA as the baseline, create `release/<base-version>` from that reviewed SHA, align the published Core versions there, and run its branch checks before tagging. This branch preparation is a conscious source decision for Templates only; never manufacture a missing Core release branch.

Check:

- GitHub authentication, repository access, branch policies, current tags/releases, workflow configuration, supported SDKs, feeds in `NuGet.Config`, and the configured announcement tools/accounts. Report missing credentials without printing them. GitHub publishing uses its existing OIDC/secrets; local NuGet publishing credentials are not required.
- Named prerequisite PRs are merged and included in the intended source. Waiting on a specified PR means monitoring that PR; implementing or merging it requires authorization for that work. No other open PR becomes a gate automatically.
- All configured package workflow `base_version` values match the new release line before branch CI. Templates stable workflow policy is checked separately: its `BASE_VERSION` and embedded Core/Studio PackageReferences must match the requested stable version, while a prerelease source must be selected explicitly or from its release branch. Version tags drive named release artifacts, but the branch preview version must also be correct. Make routine preparation changes on the intended release branch when needed.
- Before a Templates RC/preview run, inspect its release workflow's tag ancestry guard. It must accept the selected `origin/release/<base-version>` or explicit prerelease source; if it only accepts `origin/main`, resolve that workflow/source mismatch in the Templates repository before publishing. Never claim a release-line source is runnable while the workflow silently rejects its tag.
- The workflow subscribes once to `release: types: [published]`. GitHub `published` covers both stable and prereleases. Use `release.prerelease` or parsed package versions for distinctions, never `event.action == published` as a stable-only test. [GitHub reference](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#release).
- Named stable releases use this order: Feedz and QA first (`promote_candidate_version` on `main` for pinned stables, or `publish_preview_feedz` for branches and `3.10.x` prerelease tags), then the tag and a published **stable** GitHub Release (not a draft, not a GitHub prerelease), then nuget.org from a `workflow_dispatch` on `main` with `promote_target` `nuget`. Pin-driven versions publish the reviewed pin's already-built bytes. A GitHub prerelease must not publish to nuget.org through this gate. Do not set `publish_nuget=true` on this workflow. Automated branch previews are separate, Feedz-only builds. Studio npm `next`/`latest` publication does not exist in core yet (pending #8725); do not expect it. If the source workflow disagrees with this policy, resolve the mismatch before release; do not weaken verification to match missing output.
- Identify advisories and build/test prerequisites early. Assess actual usage and document disposition; a known warning from a prior release is evidence, not permanent acceptance. Keep unrelated upgrades out of the release. New material unresolved risks or failures require an explicit resolution before irreversible publication.

Before creating a named release, perform a publishing credential preflight for
each repository whose workflow publishes packages (`elsa-core` and `elsa-templates`; the folded repositories are not checked). Publishing to nuget.org uses
Trusted Publishing: the `NuGet/login` (OIDC) step exchanges a GitHub OIDC token
for a short-lived key under the Trusted Publishing policy owned by the nuget.org
user it is given, so no long-lived `NUGET_API_KEY` secret is used. Check only
secret metadata (repository or organization level), and only the secrets each
repository's `.github/workflows/packages.yml` actually reads:

| Repository | Secrets read by `packages.yml` | Also confirm |
| --- | --- | --- |
| `elsa-core` | `NUGET_USER` (nuget.org policy owner), `FEEDZ_API_KEY`, `FEEDZ_API_KEY_BASE64` (Feedz npm) | nuget.org Trusted Publishing policy for `packages.yml` |
| `elsa-templates` | `NUGET_USER`, `FEEDZ_API_KEY` | nuget.org policy |

Never print or copy a secret value. The check stops on any API error rather
than treating it as a missing secret or passing on partial data. Paste it into
any shell (zsh or bash, including macOS `/bin/bash` 3.2); it runs in its own
`bash` process, so it leaves your shell's options alone:

```bash
bash <<'EOF'
set -euo pipefail
check() {
  repository=$1; shift
  repo_names=$(gh api "repos/$repository/actions/secrets" --paginate --jq '.secrets[].name') \
    || { echo "Cannot read secret metadata for $repository" >&2; exit 1; }
  org_names=$(gh api "repos/$repository/actions/organization-secrets" --paginate --jq '.secrets[].name') \
    || { echo "Cannot read organization secret metadata for $repository" >&2; exit 1; }
  for secret in "$@"; do
    printf '%s\n%s\n' "$repo_names" "$org_names" | grep -Fx "$secret" >/dev/null \
      || { echo "Missing $secret metadata for $repository" >&2; exit 1; }
  done
}
check elsa-workflows/elsa-core NUGET_USER FEEDZ_API_KEY
check elsa-workflows/elsa-templates NUGET_USER FEEDZ_API_KEY
echo "Publishing credential preflight passed."
EOF
```

The "Also confirm" column is a manual check in the nuget.org and npmjs.com
settings; the GitHub API cannot read those policies.

When a `packages.yml` changes which secrets it reads, update the table and the
`check` lines with it. Run the equivalent check for separately configured publishers.
Secret presence does not prove a value is valid. In `elsa-core`, a key that resolves empty at publish time (a missing Feedz
secret, or an OIDC login that returned no key) fails the job before any push
with an `::error::` line naming the empty key's feed, and nothing is published
to that feed; fix the credential and rerun the job. `elsa-templates` has no such
guard yet (follow-up under #8600). Never substitute a local key or put a secret
in workflow-dispatch input.

Use a persistent directory outside the repositories, for example `~/.codex/releases/elsa/3.9.0`. It holds source bindings, notes, artifact manifests/downloads, reports, and post receipts. Keep one release owner; the checkpoint uses an OS lock for concurrent updates. Do not run multiple publishing agents for the same version.

Initialize the plan (local state only):

```bash
python3 <skill>/scripts/release_train.py --state <run>/state.json init \
  --version 3.10.0 --repos-root <parent-of-the-core-checkout> \
  --repositories core --no-containers
```

Optional arguments: `--kind stable|rc|preview`, `--repositories core` (the profile still lists `studio`, `extensions` and `templates`; never select `studio` or `extensions`), `--source core=3.10.0-rc1` (use `--source core=origin/main` when the line has no `release/<base-version>` branch yet, because the helper otherwise resolves `origin/release/<base-version>`), repeated `--pr <URL>`, `--no-announcements`, `--no-post-refresh`, `--no-containers`, and `--profile <JSON>`. The flags are independent. Use `--no-containers` to bypass the helper’s retired Apps checkpoint. Track current Core image evidence separately. A named subset includes its upstream repositories as verification-only dependencies; do not publish those implicitly. Do not select `templates` in the helper yet: the profile declares `studio` as a Templates upstream, so the helper would read the `elsa-studio` repository's GitHub releases, which is off limits. Run the Templates stage by hand (sections 3 to 5 describe the checks, `release.py` works on the Templates repository) and record what you verified, until the profile has a core-only upstream for Templates. The post-release receipt scope contains only the selected repositories.

The helper profile still points its container checkpoint at the retired Apps publisher. Initialize with `--no-containers` and follow the Core image procedure in section 6.

Repeating `init` with identical inputs preserves progress. Conflicting inputs fail rather than overwrite an in-flight plan.

## 2. Follow the next phase

```bash
python3 <skill>/scripts/release_train.py --state <run>/state.json status
```

The helper inspects current GitHub releases, resolved tag SHAs, exact release-event workflow runs, and successful required jobs. For a pinned Core stable, that release-event run is the tag check only: nuget.org completion is the later `main` `workflow_dispatch` with `promote_target` `nuget`. Verified package receipts are bound to manifest/report hashes and the immutable source. Stored `running` text is never evidence of a live job. Recheck actual package feeds on a long-delayed resume or any provenance concern.

`adopt-existing` → reconstruct the binding at the returned immutable tag SHA, recover its published notes, generate the source inventory, and verify published packages; do not create another release. For a pinned Core stable, verify nuget.org from the `main` `promote_target` `nuget` dispatch against the pinned candidate bytes, not the tag run's `elsa-nuget-packages` artifact. `prepare` → create an isolated worktree from the selected source, prepare and validate it. `publish` → run the reviewed release helper. `wait-for-run` → observe the returned run ID. `repair-pipeline` → diagnose that run. `verify-packages` → verify the downloaded artifacts. `wait-for-upstream` → complete the indicated dependency. `containers` → bind Apps source and package versions, dispatch or reconcile the Apps workflow, download its exact receipt artifact, and live-verify image tags/digests/platforms/smoke checks. `sites` → follow [post-release site guidance](post-release-sites.md), update the enabled website/documentation targets, and record live production receipts. `announcements` → follow the announcement skill. `adopt-containers` and `adopt-post-refresh` → explicitly upgrade a legacy checkpoint; use `--targets website` for a website-only follow-up on an already completed release and preserve its existing announcement receipts. `missing-upstream-release` for a verification-only dependency requires the missing upstream release to exist, or new authorization to expand scope.

`adopt-containers` preserves any saved container inventory. For a legacy checkpoint without one, it uses the default profile or an explicit `adopt-containers --profile <JSON>`; that profile must match all saved release policy, including repository configuration. An explicit conflicting profile is rejected even when the container gate already exists. Adoption does not replace an existing gate or its receipts.

Poll live jobs/feeds at a bounded interval (typically 30–60 seconds, then back off). A timeout is not failure and must not start a replacement run. Announce meaningful changes rather than narrating identical polls. Use the environment's persistent goal or a single supported heartbeat if waiting beyond the active turn; preserve state and stop the monitor at completion.

## 3. Prepare and validate Core, then Templates

Preserve the saved checkout. Create an isolated `codex/release-<version>` worktree from the intended source. Validate Core first. Only after verified Core publication may the Templates worktree's package references change:

```bash
python3 <skill>/scripts/release_train.py --state <run>/state.json align \
  --repo templates --repo-path <templates-worktree>
# Review the declared files, then repeat with --execute.
```

The helper updates only the configured declarations and checks upstream evidence live. Core has no upstream. Templates updates its package project, workflow `BASE_VERSION`, all embedded Elsa PackageReferences, Studio branding literals, and the test fixture's expected Elsa version. It rejects missing/duplicate declarations and dirty tracked worktrees. Repeated alignment of already-correct values is harmless. Do not update dependency caches or source npm placeholder versions as substitutes for the configured package references.

Use the source repository's current AGENTS/build/workflow instructions. As of this profile:

- Core: relevant regression coverage plus the branch workflow's unit/integration/component and package build checks (the Studio and Extensions projects are built and tested in the same `Elsa.sln` run, and the `studio-clientlibs` suite in PR checks builds the Studio browser bundles); real host/API smoke tests when the prerequisite touches endpoint discovery or hosting.
- Templates: fresh `Elsa.Templates.slnx` restore/build/test, followed by the generated template matrix below. The Templates workflow must produce exactly the `Elsa.Templates` package in its `elsa-template-packages` artifact and must pass `Build packages`, `Publish to feedz.io`, and `Publish to nuget.org` for a named release. Its embedded Elsa references are checked from the source files against the known published package IDs from its configured upstreams (Core and Studio).

Use `--force --no-cache` restores for changed upstream packages and inspect `project.assets.json` for exact resolved versions and package provenance. Verify all supported target frameworks via the repository's build. Record commands, exit results and intentional service-dependent test skips against the exact commit. Resolve failures; do not replace broad required checks with a convenient small passing subset.

For Templates, the required generated matrix covers at least:

| Template | Required generated variants | Required checks |
| --- | --- | --- |
| `elsa-server` | each supported feature model and persistence option in the source test matrix, with every source `.template.config/template.json` present | restore from the published `Elsa.Templates` version, build, start the host, and verify the health/API endpoint and configured identity login path |
| `elsa-studio` | each supported server hosting mode and authentication provider in the source test matrix | restore from the published package, build, start the host, verify the browser route and all WASM framework/static assets, and complete the configured sign-in smoke check |
| `elsa-combined` | representative feature-model, persistence, hosting, and authentication combinations, including each conditional project-reference branch | restore from the published package, build, start the host, verify the browser route and WASM framework/static assets, and complete the configured sign-in plus workflow API smoke check |

Run the matrix from an isolated temporary directory after installing the exact published package (`dotnet new install Elsa.Templates::<version> --nuget-source <verified-feed>` or the equivalent local package source). Do not substitute an unversioned or preview template package. For browser-hosted variants, a server `200` or successful compilation is insufficient: load the actual route in a browser, check framework/ICU/static asset requests for failures, and complete the sign-in route with a configured test identity. Capture the selected template parameters, generated project package references, build/startup result, browser/WASM asset result, authentication result, and package URL in the release record. A package's successful NuGet verification does not replace these generated-project checks.

For generated-project validation on macOS, resolve both the output directory and build working directory to their canonical filesystem paths before building (for example, `/private/tmp` rather than its `/tmp` symlink). A build through a symlink can emit incorrect Razor page identifiers, so regenerate and rebuild from a canonical path before diagnosing a missing fallback page. Do not carry routing workarounds from an old generated directory into release source without reproducing the failure from the current package.

Check each selectable hosting mode explicitly. Verify the root and login routes repeatedly, confirm the selected Server or WebAssembly boot script loads, and complete browser sign-in followed by an authenticated workflow API request. A prerendered sign-in form, an HTTP 200, or a successful direct API login does not prove that the browser is interactive. Give hybrid host pages distinct non-root routes so the configured fallback selects the correct mode. For .NET 10 hosts whose components come entirely from packages, verify that framework scripts are included; [Microsoft documents `RequiresAspNetWebAssets`](https://learn.microsoft.com/en-us/aspnet/core/blazor/project-structure?view=aspnetcore-10.0#location-of-the-blazor-script) for hosts without a local `.razor` component. Restore after changing this property because the SDK resolves the framework asset pack during restore. When using a different test port, adapt the generated browser client's backend configuration as well as the server settings, and record the override in the evidence.

Review and commit only intended changes. Integrate into the intended release branch according to actual branch protection: ordinary fast-forward where permitted, otherwise PR plus required checks/review and authorized merge. The explicit full-release instruction includes routine dependency/version integration. It does not authorize bypassing branch protection, unrelated fixes, or changing existing release tags. Wait for branch CI build/test/pack success before tagging. An independent preview feed upload need not delay a stable tag once that validation passed.

## 4. Freeze notes, package inventory, and source

Generate and curate notes using [release-note guidance](release-notes.md). `release_notes.py` refuses overwriting an existing file unless explicitly requested. Remove its scaffold marker after review, retain the version metadata, and include every commit/PR in the selected range. Use the tested SHA for gathering commits and the destination version in the displayed comparison. Notes must describe the final source, including stable dependency alignment.

After validation and integration, generate the expected inventory by evaluating the solution's project properties, independently of the downloaded artifact set:

```bash
python3 <skill>/scripts/package_manifest.py --state <run>/state.json \
  --repo core --repo-path <core-worktree> --output <run>/core-manifest.json
python3 <skill>/scripts/release_train.py --state <run>/state.json bind \
  --repo core --repo-path <core-worktree> --commit <tested-SHA> \
  --manifest <run>/core-manifest.json --notes-file <run>/core-notes.md
```

Repeat for Templates at its turn. The manifest records expected NuGet IDs/versions, source SHA, feeds, upstream dependency versions, and npm IDs/dist-tags (empty until #8725 adds npm publication). The Templates manifest must contain exactly `Elsa.Templates`, plus source-derived expectations for every embedded project and `.template.config/template.json` in the package's content. Its embedded Elsa PackageReferences are checked against the exact requested version and known published Core package IDs, preserving each conditional project-reference variant. Binding regenerates these expectations from the checked-out source and already-bound upstream manifests before freezing the source; a hand-edited or incomplete expectation fails. The Core sample has its own fixed source version; its explicitly documented artifact-only exception must remain anchored to that source declaration. Do not silently discard unexpected artifacts or change the expected package count to match an incomplete download.

Binding checks the worktree, source, notes and policy. A prepublication correction can use `bind --replace` after review, fresh validation and integration; it refuses replacement once the remote tag or release exists. After tagging, repair only publication/infrastructure without changing source. A source fix needs a new release version and a concrete user decision.

## 5. Publish and verify before proceeding

Show the resolved repository, SHA, tag, kind and notes in a progress update. Run the helper dry-run, inspect it, then execute under the user's existing release authorization:

```bash
python3 <skill>/scripts/release.py --repo-path <worktree> \
  --source-ref <bound-SHA> --tag <version> --release-kind <kind> \
  --notes-file <bound-notes-file>
# Same arguments plus --execute after reviewing the dry-run.
```

Matching existing tags/releases are reused. A different SHA, version/kind, or draft status fails. Do not force-push or recreate a tag. Re-run `status`; retain the returned release run ID. It must be a release-event run at the exact tag and SHA. Keep those tag checks. For a pinned Core stable, that run has no nuget.org publisher: after Feedz QA and the published GitHub Release, record the `main` `workflow_dispatch` with `promote_target` `nuget` and require `publish_candidate_nuget` to succeed. Do not treat a green tag-run build as nuget.org completion.

If the original release run has exactly one infrastructure failure in its
configured `Publish to nuget.org` job, preserve that failed run, its immutable
tag, and its artifact. Do not retag, recreate the release, or rerun the package
build. Correct the workflow's explicit recovery path and dispatch it against the
reviewed workflow source SHA. Record an `approved_source_commit` from the
canonical default branch as an independently reviewed source anchor. The recovery
may run from an infrastructure repair commit rather than the release tag; record
that SHA and verify its full tree against the approved anchor. It must consume the original configured artifact and run only the
NuGet publication; a successful `Build packages` job is a rebuild, not recovery.
The recovery workflow must upload a machine-readable `recovery-receipt.json` in
the configured `elsa-template-recovery-evidence` artifact. Download the artifact
ZIP and record its live artifact metadata along with the operator receipt. The
operator receipt includes:

```json
{
  "repository": "elsa-workflows/elsa-templates",
  "version": "3.8.0",
  "tag": "3.8.0",
  "source_commit": "<bound-source-sha>",
  "approved_source_commit": "<approved-default-branch-commit>",
  "original_release_run": {
    "id": 33977531328,
    "failed_jobs": ["Publish to nuget.org"]
  },
  "artifact": {
    "id": 123456,
    "name": "elsa-template-packages",
    "run_id": 33977531328,
    "digest": "sha256:<github-artifact-digest>",
    "size_in_bytes": 12345
  },
  "recovery_run": {
    "id": 33977531329,
    "event": "workflow_dispatch",
    "publish_job": "Publish to nuget.org",
    "artifact_id": 123456,
    "artifact_digest": "sha256:<github-artifact-digest>",
    "workflow_sha": "<reviewed-recovery-workflow-sha>"
  },
  "evidence": {
    "id": 123457,
    "name": "elsa-template-recovery-evidence",
    "run_id": 33977531329,
    "digest": "sha256:<github-evidence-artifact-digest>",
    "size_in_bytes": 456
  },
  "target": {
    "registry": "nuget.org",
    "package_ids": ["Elsa.Templates"],
    "version": "3.8.0"
  }
}
```

The downloaded `recovery-receipt.json` must contain the same version, recovery
run ID and workflow SHA, the original release run ID/source commit, the original
artifact ID, name, run ID, digest and size, and the exact NuGet target/package IDs. The
operator-provided approved source commit is checked against the repository's live
default-branch history and the recovery commit's full tree. This
machine-readable evidence is produced by the reviewed workflow and is checked
against GitHub's live artifact metadata; a self-authored operator receipt is not
evidence by itself.

Its contents are shaped like this (the workflow writes the live values):

```json
{
  "schema": 1,
  "repository": "elsa-workflows/elsa-templates",
  "version": "3.8.0",
  "original_source_commit": "<original-release-head-sha>",
  "recovery_run_id": 33977531329,
  "recovery_workflow_sha": "<recovery-workflow-head-sha>",
  "original_release_run_id": 33977531328,
  "original_artifact": {
    "id": 123456,
    "name": "elsa-template-packages",
    "run_id": 33977531328,
    "digest": "sha256:<github-artifact-digest>",
    "size_in_bytes": 12345
  },
  "target": {
    "registry": "nuget.org",
    "package_ids": ["Elsa.Templates"],
    "version": "3.8.0"
  }
}
```

Validate and register it against the checkpoint:

```bash
python3 <skill>/scripts/release_train.py --state <run>/state.json record-recovery \
  --repo templates \
  --receipt <run>/templates-nuget-recovery.json \
  --evidence-archive <run>/recovery-evidence.zip
```

The command checks the live tag/source, original release run and jobs, exact
artifact ID/digest/size, approved source ancestry and tree, recovery workflow SHA
and dispatch event, the successful NuGet job, evidence artifact metadata, archive
hash and contents, and the exact target package/version. It accepts only the sole
configured NuGet failure with every other expected job successful; it rejects
unknown failed jobs, duplicate or renamed jobs, retag, rebuild, artifact mismatch,
forged/missing evidence, unreviewed workflow source, or target mismatch.
The checkpoint retains both run IDs and the original failure history, then
requires normal package verification against the recovery run. A failed or
ambiguous recovery remains `repair-pipeline`.

Download every artifact configured by that source workflow into a dedicated `<run>/<repo>-artifacts/` directory using `gh run download <run-id> --repo <owner/repo> --name <artifact-name> --dir <directory>`. For a pinned Core stable, do not download `elsa-nuget-packages` from the tag's release-event run: that artifact is a fresh tag-run build, and the candidate promotion dispatch does not upload it. Verify Core NuGet against the pinned candidate bytes that `publish_candidate_nuget` published (the dispatch's `consolidated-candidate-transport` plus live nuget.org content against the pin hashes). There is no npm archive until #8725. Download Templates' `elsa-template-packages` artifact separately from the Templates release run. For a NuGet recovery, download the recovery artifact bytes directly and preserve the ZIP because its hash is the provenance check:

```bash
gh api "repos/elsa-workflows/elsa-templates/actions/artifacts/<evidence-artifact-id>/zip" \
  > <run>/recovery-evidence.zip
```

Pass that ZIP to `record-recovery` before package verification. The helper checks
the ZIP's SHA-256 against GitHub's artifact digest and parses the single
`recovery-receipt.json` member. Verify:

```bash
python3 <skill>/scripts/release_train.py --state <run>/state.json verify \
  --repo core --artifacts <run>/core-artifacts
```

`verify_packages.py` compares the explicit manifest with local artifacts and actual published feed content, handles NuGet repository signing, and checks npm integrity/dist-tags. For Templates it also compares every embedded project file and Elsa PackageReference in the nupkg against the bound source and known published upstream IDs. Each attempt writes a report even when indexing is incomplete. Retry missing/not-yet-indexed packages with backoff; diagnose provenance mismatches rather than calling them propagation delays. Never accept a queued/uploaded state as package availability. Once Core verifies, prepare Templates.

Verify the applicable Core image outputs separately from NuGet before updating sites or announcing the release.

## 6. Container images

The [Community image workflow](../../../../.github/workflows/docker-publish.yml) publishes the server, Studio, and combined images to Docker Hub from accepted stable or preview tags. Before creating a release tag, check the trigger and publisher in the selected source revision. For an in-scope publication, bind the completed run to the tag commit and verify the exact version, live registry digests, amd64 and arm64 manifests, and per-platform image startup. Verify floating tags according to the workflow's rules for stable and preview releases.

The [React Studio Preview workflow](../../../../.github/workflows/studio-react-release.yml) coordinates the Preview image and npm packages through the protected `react-studio-release` environment. Follow the [Preview release procedure](../../../../studio/docs/releases/3.11.0-react-studio-preview.md) when that release is in scope.

Use `--no-containers` for the release-train helper because its container subcommands still target the retired Apps workflow. Record the applicable Core workflow runs and live verification separately. Report the images and tags that the registry checks actually verified.

## 7. Refresh sites, announce, recover, and finish

After package verification, follow [post-release site guidance](post-release-sites.md). Update and live-verify the configured Elsa Hub website and Elsa GitBook documentation targets in the selected scope. Review pre-existing Lovable unpublished changes before publishing, include only release-related changes, and preserve unrelated work. A merged docs PR, a Lovable queue acknowledgement, or a preview URL without production verification is not completion. Record each verified target:

```bash
python3 <skill>/scripts/release_train.py --state <run>/state.json record-site \
  --target website --receipt <run>/website-receipt.json
python3 <skill>/scripts/release_train.py --state <run>/state.json record-site \
  --target documentation --receipt <run>/documentation-receipt.json
```

Only after the enabled site targets are verified, invoke [Elsa Release Announcements](../../elsa-release-announcements/SKILL.md) with the verified releases and notes. Use configured Discord, LinkedIn, and X destinations; discover and verify live accounts. The release request includes these standard posts unless explicitly overridden. Draft and review factual copy as part of the task, then publish now. Retain per-channel intent/message IDs before retrying, and verify actual sent state, exact text, public URLs and Discord crossposting.

The connector's verified result can be recorded as a small JSON receipt containing `id`, `url`, `text`, `status: sent` (or `published`), `error: null`, and for Discord `crossposted: true`. Record it:

```bash
python3 <skill>/scripts/release_train.py --state <run>/state.json record-announcement \
  --platform linkedin --receipt <run>/linkedin-receipt.json \
  --message-file <run>/linkedin.txt
```

The checkpoint validates receipt content and hashes, but does not replace the connector's live `get_post` verification. On an interrupted social publish, reconcile the recorded intent and current channel posts before sending anything again. Verify Discord with the bot API and LinkedIn/X with their connector. Queue status is only completion when the user requested scheduling. A legacy checkpoint reports `adopt-post-refresh`; adopt it explicitly, and use `--targets website` when only the website needs to be refreshed on an already completed release. Do not create a new publication or repost existing announcements for that follow-up.

Finally rerun `status`, audit the exact release/version/source/workflow and feed evidence, verify all requested social results, save a concise completion record, stop any heartbeat, and report release/post URLs plus any material limitation. Complete a persistent goal only after this audit.

## Consolidated 3.10.0 candidate preparation (nonpublishing)

Use [consolidated-feedz-profile.json](consolidated-feedz-profile.json) for the
single Core-owned lockstep candidate, including the Extensions and Studio
projects that now live in elsa-core and Elsa.SamplePackage at **3.10.0**. Its fixed-package exceptions are empty.
Feedz is the eventual 3.10 target. This profile prepares a candidate; it is not
an ordinary release-train profile or publication approval. The existing
[elsa-profile.json](elsa-profile.json) remains the four-repository 3.8/3.9
maintenance procedure, including its legacy SamplePackage 1.0.1 exception;
its Studio, Extensions and Apps parts are retired (see Scope above).
Templates remains a separate source/release stage outside Elsa.sln. npm
ownership is **undecided** and no npm publication is part of this procedure;
packing the imported projects through `packages.yml` and the npm pair are
tracked in [#8725](https://github.com/elsa-workflows/elsa-core/issues/8725).

First review a coherent implementation head and evaluated inventory comparison.
The dedicated `prepare-consolidated-release-candidate.yml` workflow runs only
on its repository-write branch push or a manual dispatch of the exact reviewed
ref. Review that workflow as trusted code before running it. PR-editable YAML
and an `if` condition do not provide an immutable authorization boundary.
The prepare and consumer jobs have contents-read and no actions-read permission;
the separate actions-read retrieval job executes fixed requests without checkout.
It supplies only original archive bytes, public artifact metadata and the
independent envelope. The pinned download action selects the same-run transport
artifact ID with `merge-multiple: true`, so inputs appear at the specified root.

For inexpensive evaluation in a clean isolated committed checkout:

```bash
python3 scripts/integration-program/prepare_consolidated_release_candidate.py \
  --version 3.10.0 --inventory-only --output /absolute/new/candidate-inventory
```

The canonical proof evaluator derives every package/exclusion from current
Elsa.sln properties. It compares IDs, project paths and exclusion reasons with
`consolidated-candidate-inventory-baseline.json`, derived from the accepted proof
inventory. The 231 package/symbol pairs and 135 excluded projects (134 IDs) are
baseline sanity evidence, never an allowlist. A difference emits
`inventory-diff.json` and stops before building. Review and commit any justified
baseline update; do not silently shrink it. The five retired Extensions Secrets
IDs stay excluded. Default imported packability remains false, and
ConsolidatedPackageProof retains its proof-only version rule. Candidate is an
explicit mutually exclusive opt-in for Release and Version=PackageVersion=3.10.0
at restore, compile and pack. A local candidate output is preparation evidence;
only the exact-head hosted run supplies an immutable artifact identity.

The producer verifies every nupkg/snupkg, dependency group, framework asset,
assembly/source identity and built Studio asset using the shared proof pipeline.
It seals every retained file in `preupload-manifest.json`, excluding that
manifest from its own file list. The immutable artifact name binds source SHA,
run ID and attempt. Retention is explicitly 30 days. After upload the no-checkout
retrieval job writes a **separate post-upload envelope** in the run summary,
recording artifact ID/name, source SHA/run/attempt, original archive digest/size,
actual expiry, the UTC retrieval time and the producer's manifest hash. This envelope stays outside the
original archive. Do not append it to the artifact, repack, relabel, or rebuild
those bytes to hand them off.

The downstream job binds the transferred envelope to the retrieval job output,
checks the retrieval-time availability snapshot and expiry before execution, verifies the original archive digest/size and
all manifest hashes/member safety **before extraction**, then restores/builds
fresh PackageReference-only consumers on net8.0, net9.0 and net10.0. Parent
props/targets/central configuration and SDK discovery are isolated. The standalone
consumer disables the SDK's implicit library-packs source and legacy NuGet fallback
folder; its strict effective-source/cache checks do not allow these caches.
Receipts
record resolved package assets, effective sources/cache, all loaded Elsa assembly
identities/informational versions and DLL hashes against exact package assets.
The Core/Slack/Studio feature handshake and actual WorkflowContexts HTTP loopback
are representative checks, not a full behavior test of every package.

Keep the original envelope, artifact link/ID, producer receipt and downstream
receipt together in the review evidence. The retrieval job checks availability at
its recorded retrieval time. Token-minimal consumers prove the exact transferred
bytes with expiry checked before execution; they cannot observe deletion of the original artifact
after retrieval. Before candidate approval or publication, independently re-read
live original artifact metadata and recheck the exact artifact ID/name, archive
digest/size, source SHA/run/attempt and expiry. A consumer receipt alone cannot
satisfy that current availability check. If the artifact expires or disappears,
it is no longer an approvable candidate. A replacement run creates a new
identity and needs the full proof again. Candidate preparation is distinct from
the unchanged earlier `3.10.0-proof.37410240989.1` archive and from future approved
publication. The #8629 proof-version persisted matrix cannot certify different
stable candidate bytes: applicable persisted compatibility checks must bind to
the admitted candidate production bytes before that candidate is published.
The 3.10.0 original artifact and its evidence are historical. Use the
version-keyed promotion mode in `packages.yml` for approved candidate releases
with an available artifact and a reviewed pin on `main`. The retired original
candidate and recovery workflows remain in Git history. Candidate
success does not imply release readiness, publication, source publisher cutover
or completion of #8219/#8220.
