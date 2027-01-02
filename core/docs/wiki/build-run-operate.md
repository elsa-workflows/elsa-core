# Build, Run, And Operate

This page collects day-to-day build, run, and operational notes for Elsa Core contributors.

## Build Commands

Restore first when working from a clean checkout or after dependency changes. The `--ignore-failed-sources` option keeps external feed hiccups from blocking packages that are available from other configured sources:

```bash
./build.sh Restore --ignore-failed-sources
```

Default NUKE build target after restore:

```bash
./build.sh
```

NUKE test target after restore:

```bash
./build.sh Test
```

Direct solution build with the same restore/no-restore pattern:

```bash
dotnet restore Elsa.sln --ignore-failed-sources
dotnet build Elsa.sln --no-restore
```

Direct solution tests:

```bash
dotnet restore Elsa.sln --ignore-failed-sources
dotnet test Elsa.sln --no-restore
```

Targeted test project:

```bash
dotnet restore core/test/unit/Elsa.Workflows.Core.UnitTests/Elsa.Workflows.Core.UnitTests.csproj --ignore-failed-sources
dotnet test core/test/unit/Elsa.Workflows.Core.UnitTests/Elsa.Workflows.Core.UnitTests.csproj --no-restore
```

ElsaScript DSL tests:

```bash
./run-dsl-tests.sh
```

## Build System

The NUKE build lives in [build/Build.cs](../../../build/Build.cs). It defines clean, restore, compile, test, and package behavior through NUKE components. Test projects are discovered as solution projects whose names end with `Tests`.

Source projects multi-target `net8.0`, `net9.0`, and `net10.0` through [core/src/Directory.Build.props](../../src/Directory.Build.props). Central package versions are in [Directory.Packages.props](../../../Directory.Packages.props), including conditional version blocks for .NET 8/9 and .NET 10.

## Run The Reference Server

The main sample host is [core/src/apps/Elsa.Server.Web](../../src/apps/Elsa.Server.Web). It wires most major modules in [Program.cs](../../src/apps/Elsa.Server.Web/Program.cs).

Restore the project and run it with:

```bash
dotnet restore core/src/apps/Elsa.Server.Web/Elsa.Server.Web.csproj --ignore-failed-sources
dotnet run --project core/src/apps/Elsa.Server.Web/Elsa.Server.Web.csproj --no-restore
```

Notable toggles in `Program.cs`:

- `useReadOnlyMode`
- `useSignalR`
- `useStructuredLogs`
- `useMultitenancy`
- `disableVariableWrappers`

The sample configures identity, default authentication, workflow management/runtime with SQLite, workflow API, fluent storage, ElsaScript blob storage, scheduling, C#, JavaScript, Python, Liquid, HTTP, and optional tenants/structured logs.

When running outside the explicit `Development` or `Demo` environments, configure a secure random JWT signing key with at least 32 ASCII characters. For the code-first reference server, prefer `Identity__Tokens__SigningKey` from an environment variable or secrets manager instead of committing the value to appsettings. Shell-based hosts use the shell feature path, for example `CShells__Shells__Default__Features__Identity__SigningKey`.

## Docker Quick Try

The root [README](../../../README.md) documents the public Docker quick start:

```bash
docker pull elsaworkflows/elsa-server-and-studio-v3:latest
docker run -t -i -e ASPNETCORE_ENVIRONMENT='Development' -e HTTP_PORTS=8080 -e HTTP__BASEURL=http://localhost:13000 -p 13000:8080 elsaworkflows/elsa-server-and-studio-v3:latest
```

That image is built from [`Elsa.ServerAndStudio.Web`](../../../studio/src/hosts/Elsa.ServerAndStudio.Web): Elsa Server API plus Elsa Studio in one process. Leave `Backend__Url` at the in-container API (`http://127.0.0.1:8080/elsa/api`) unless you are intentionally pointing Studio at a different server. `HTTP__BASEURL` is the public URL for HTTP activities, not Studio's API client. Health checks live at `/health/live` and `/health/ready`. `GET /` is the Studio dashboard. HTTP endpoint activities listen under `/workflows`. Workflow and identity data share `elsa_workflows.db` in the container working directory.

The same source-built Community images are also published as `elsaworkflows/elsa-server-v3` and `elsaworkflows/elsa-studio-v3`. `elsa-studio-v3` is UI-only; see the [Studio image upgrade note](../../../studio/docs/docs/migrations/elsa-studio-v3.md). Every accepted tag publishes that exact version. Stable `3.X.Y` also moves `X.Y` when it is the highest stable tag on that line, and `latest` when it is the highest stable 3.x tag. Preview tags never move `X.Y` or `latest`. The publisher is [`.github/workflows/docker-publish.yml`](../../../.github/workflows/docker-publish.yml). The `docker-smoke` suite in [PR checks](../../../.github/workflows/pr.yml) builds those Dockerfiles for TLS smoke tests without pushing.

Production containers must inject a secure JWT signing key through environment variables or a secrets manager. The appsettings placeholder and known public sample keys are rejected during startup outside `Development` or `Demo`.

Default development login is available only when a development configuration explicitly provisions it:

```text
Username: admin
Password: password
```

Do not use development credentials in production.

### Verify a Community image and retrieve its SBOM

Open the [Community image publisher run](https://github.com/elsa-workflows/elsa-core/actions/workflows/docker-publish.yml) for the release in the official repository. Require the matching **Publish**, **Attest** and **Tag** jobs to have succeeded, including when a sibling image fails in that run. Its build job summary gives the Docker Hub image and immutable digest. Obtain the expected product commit from the official release tag. For a tag push or a manual dispatch from that exact tag, the workflow ref is that tag and its commit is the product commit. For a manual dispatch from main, use `refs/heads/main` and the reviewed workflow commit from the run, and check the product commit separately. For maintenance releases, dispatch from main with the existing version tag as the input. The workflow rejects other refs before registry login. The 3.10 maintenance line publishes Server and combined. Automatic tag-push verification on that line requires the [maintenance publisher backport](https://github.com/elsa-workflows/elsa-core/issues/9318) in the tagged commit.

With an authenticated GitHub CLI, Python 3.9+ with the `jsonschema` 4.x package and [ORAS 1.4](https://oras.land/docs/installation/), set the values for the release you intend to consume. The GitHub attestation verifies the publisher identity and exact index. Run the platform verifier from the reviewed tooling revision:

```sh
# Set IMAGE to the full docker.io/<repository>@sha256:<digest> from the matching job.
# Set WORKFLOW_REF, WORKFLOW_COMMIT and PRODUCT_COMMIT as described above.
gh attestation verify "oci://$IMAGE" --repo elsa-workflows/elsa-core \
  --signer-workflow elsa-workflows/elsa-core/.github/workflows/docker-publish.yml \
  --source-ref "$WORKFLOW_REF" --source-digest "$WORKFLOW_COMMIT" &&
python3 scripts/docker/verify_community_image.py "$IMAGE" \
  --source-commit "$PRODUCT_COMMIT" --output elsa-image-evidence
```

The verifier reads indexed manifests and evidence blobs without pulling the image filesystem. It checks each runnable platform's configuration and source revision, hashes the evidence, and matches its in-toto subject to the corresponding Linux amd64 or arm64 manifest. For each architecture it writes an SPDX JSON package inventory and a SLSA v1 provenance predicate. The SPDX inventory covers the final image, including detectable distribution and application packages. The verifier validates the document against the checksum-pinned official SPDX 2.3 JSON schema and requires distribution packages, the architecture-specific ASP.NET runtime and the Elsa entry assembly for that image. It matches each required package name and version to its package URL. For offline verification, pass a saved copy of the [pinned schema](https://raw.githubusercontent.com/spdx/spdx-spec/6f2cb47d13db19b12c23885573b22ef32ec1ada5/schemas/spdx-schema.json) with `--spdx-schema` and a local OCI layout with `--oci-layout --image-name <Community image name>`. Source-built project references and minified frontend bundles may have less component detail than their producer build inventories. A consumer can pin the verified index or its printed platform digest in a deployment.

The build stages its index by digest on Docker Hub. The workflow promotes the exact version tag first, followed by eligible minor and latest aliases, only after GitHub signature verification. Every promotion attempt rechecks the product tag and latest eligible stable versions, including a retry of a failed job. An interrupted promotion may leave some aliases at their previous signed digests. Verify the digest for each alias you consume. The signer stores its signed index attestation on GitHub. BuildKit stores the platform predicates on Docker Hub under that index. Earlier releases may carry provenance only.

## ASP.NET Middleware Order

The reference server pipeline is a useful ordering guide:

1. developer exception page in development
2. CORS
3. health checks
4. routing
5. authentication
6. authorization
7. tenants
8. workflow API
9. JSON serialization error handler
10. workflow HTTP endpoint middleware
11. controllers
12. Swagger UI in development
13. SignalR workflow hubs if enabled
14. structured logs hub if enabled

See [Program.cs](../../src/apps/Elsa.Server.Web/Program.cs).

## Operational Endpoints

With default route prefix `elsa/api`, runtime admin endpoints include:

- `GET /elsa/api/admin/workflow-runtime/status`: requires `read:workflow-runtime`; `ManageWorkflowRuntime` is also accepted for backward compatibility.
- `POST /elsa/api/admin/workflow-runtime/pause`: requires `ManageWorkflowRuntime`.
- `POST /elsa/api/admin/workflow-runtime/resume`: requires `ManageWorkflowRuntime`.
- `POST /elsa/api/admin/workflow-runtime/force-drain`: requires `ManageWorkflowRuntime`.

Structured log diagnostics endpoints include:

- `GET|POST /elsa/api/diagnostics/structured-logs/recent`
- `GET /elsa/api/diagnostics/structured-logs/sources`
- `GET /elsa/api/diagnostics/structured-logs/storage`

Console log diagnostics endpoints include (when `Elsa.Diagnostics.ConsoleLogs` is enabled):

- `POST /elsa/api/diagnostics/console-logs/recent`
- `GET /elsa/api/diagnostics/console-logs/sources`

Health checks are mapped to `/` and `/health/live` for process liveness and `/health/ready` for Elsa runtime readiness in the reference server. See [Health Checks](health-checks.md) for Kubernetes liveness/readiness recommendations and Elsa-specific runtime readiness probes.

## Signed workflow links

The built-in SAS token service issues links scoped to their payload type. Bookmark resume links
apply to one bookmark on one workflow instance. Event links apply to one named event on one
instance. Older Elsa-issued links with complete identifiers continue to work until their original
expiry. Regenerate a link from the intended activity if its original target is incomplete.

When upgrading a cluster, move public workflow-link traffic to upgraded nodes together. Older
nodes cannot read newly issued version 2 links. Keep the deployment's ASP.NET Core Data
Protection keys and application discriminator consistent across nodes.

## Runtime Knobs

Common runtime-related options in the reference host:

- `RuntimeOptions.InactivityThreshold`
- `BookmarkQueuePurgeOptions.Ttl`
- `BookmarkQueueWorkerOptions.ProcessThrottle`
- `CachingOptions.CacheDuration`
- `IncidentOptions.DefaultIncidentStrategy`
- `RecurringTaskOptions.MaxDegreeOfParallelism`
- `TenantActivationOptions.MaxDegreeOfParallelism`
- recurring task schedules for trigger queue, bookmark queue purge, and interrupted workflow restart

Tenant activation (host start and tenants added by a refresh) activates tenants one after another by default. `TenantActivationOptions.MaxDegreeOfParallelism` (default 1; `-1` is unbounded) lets tenants activate in parallel; values above 1 run the tenant-activated handlers and startup tasks of different tenants concurrently, so custom ones must be thread-safe. Each activation runs the tenant's startup tasks, which usually hold a database connection, so the value also bounds the connections activation holds. Migrations of one database run once while the other tenants of that database wait for them. See the [parallel tenant activation migration note](../migrations/parallel-tenant-activation.md).

Recurring tasks use one timer per task type and run once per tenant, with `MaxDegreeOfParallelism` bounding the concurrent tenant runs of each task type (not globally); tasks marked `[RunOnceForAllTenants]` run once per cycle.

The interval is measured between run starts, not from the end of the previous run: a 5 second task that takes 4 seconds runs every 5 seconds (previously the next run was scheduled after the previous one finished, so every 9 seconds). A tick starts a run for every tenant without waiting; a run that takes longer than the interval skips the following ticks for that tenant and never overlaps with itself. If `MaxDegreeOfParallelism` runs of one task type hang, the other tenants of that task type wait for a free slot.

Structured logs options include recent log capacity, query size, source heartbeat timeout, redaction settings, and storage provider options.

## Local Development Notes

- Prefer targeted builds/tests while iterating.
- Use `rg` to find feature registration and endpoint routes.
- Keep package version changes centralized in [Directory.Packages.props](../../../Directory.Packages.props).
- Avoid provider-specific assumptions in core modules.
- When changing middleware, verify both code-first host setup and shell-feature setup if applicable.

## Release And Package Notes

Package behavior is controlled by the NUKE build and project metadata. Because source projects multi-target three frameworks, package upgrades should be checked against all target frameworks and provider packages. Persistence changes usually need extra scrutiny because each provider package may need migrations or compatibility updates.
