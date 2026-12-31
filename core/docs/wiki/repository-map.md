# Repository Map

Elsa Core is organized as a large multi-project .NET solution. The repo favors small, independently packaged modules over one monolith.

## Top-Level Layout

| Path | Purpose |
| --- | --- |
| [core/src/apps](../../src/apps) | Runnable reference hosts, load-balancer host, modular server host, and sample package. |
| [core/src/modules](../../src/modules) | Elsa product modules: workflow engine, runtime, management, APIs, HTTP, identity, persistence, diagnostics, scripting, scheduling, tenants, labels, resilience, and more. |
| [core/src/common](../../src/common) | Shared infrastructure such as feature/module plumbing, mediator, API helpers, and test helpers. |
| [core/src/clients](../../src/clients) | Client packages, currently including the Elsa API client. |
| [extensions/src](../../../extensions/src) | Extension packages consolidated from the former Elsa Extensions repository. Organized by category: actors (ProtoActor), agents (AI/OpenAI/Azure OpenAI), alterations (MassTransit), distributed caching, CMS (Orchard Core), communication (Slack), connections lifecycle, data (CSV), DevOps (GitHub), diagnostics/logging (Console, Serilog, OpenTelemetry), drop-ins, email, HTTP OpenAPI, IO, LDAP, MQTT, alternative persistence (Dapper, Elasticsearch, MongoDB), retention, alternative runtimes (ProtoActor), scheduling (Quartz, Hangfire), extended secrets, service bus (Azure Service Bus, Kafka, MassTransit), SQL, storage (Azure, files), telecom (Telnyx), workflow contexts, and [Elsa.Testing.Extensions](../../../extensions/src/Elsa.Testing.Extensions). See [Extensions documentation](../../../extensions/docs/README.md) for the inventory. |
| [core/test/unit](../../test/unit) | Fast unit tests scoped to individual modules or services. |
| [core/test/integration](../../test/integration) | In-process tests that compose multiple Elsa services. |
| [core/test/component](../../test/component) | Larger host-level and persistence-oriented scenarios. |
| [core/test/performance](../../test/performance) | Benchmark and throughput-oriented tests. |
| [build](../../../build) | NUKE build project and CI build wiring. |
| [core/docs](..) | Core guides, QA notes, specifications and this wiki; shared ADRs and integration records live under root `docs/`. |
| [core/docs/specs](../specs) | Spec Kit feature specs, plans, tasks, contracts, and quickstarts. |
| [design](../../../design) | Logos, screenshots, and visual assets used by public docs and README files. |

## Major Module Families

| Family | Projects | What they own |
| --- | --- | --- |
| Common | [Elsa.Common](../../src/modules/Elsa.Common) | Shared cross-module infrastructure: common models (`VersionOptions`, `Page`, `PageArgs`), serialization type registry and type aliases, multitenancy contracts and entities, recurring task abstractions, shell handler helpers, and foundation features (mediator, system clock, string compression, default formatters). |
| Base host package | [Elsa](../../src/modules/Elsa) | `AddElsa`, `ElsaFeature`, default workflow feature wiring. |
| Workflow engine | [Elsa.Workflows.Core](../../src/modules/Elsa.Workflows.Core) | Activities, execution contexts, pipelines, serialization, variables, bookmarks, graphs, flowchart primitives. |
| Workflow management | [Elsa.Workflows.Management](../../src/modules/Elsa.Workflows.Management) | Definitions, instances, stores, import/export, materializers, validation, descriptors. |
| Workflow runtime | [Elsa.Workflows.Runtime](../../src/modules/Elsa.Workflows.Runtime), [Elsa.Workflows.Runtime.Distributed](../../src/modules/Elsa.Workflows.Runtime.Distributed), [Elsa.Workflows.Runtime.Dashboard](../../src/modules/Elsa.Workflows.Runtime.Dashboard) | Dispatch, triggers, bookmark queues, runtime logs, background activity scheduling, recovery, distributed runtime support, and dashboard shell features. |
| Workflow admission | [Elsa.Workflows.Admission](../../src/modules/Elsa.Workflows.Admission), [Elsa.Workflows.Admission.Persistence.EFCore](../../src/modules/Elsa.Workflows.Admission.Persistence.EFCore), [PostgreSql](../../src/modules/Elsa.Workflows.Admission.Persistence.EFCore.PostgreSql) | Durable event admission control: admission authorities, value and definition fingerprints, tenant-aware admission stores, and EF Core persistence. See [durable event admission guide](../guides/durable-event-admission.md). |
| Alterations | [Elsa.Alterations](../../src/modules/Elsa.Alterations), [Elsa.Alterations.Core](../../src/modules/Elsa.Alterations.Core) | Bulk alteration of running workflow instances: alteration plans, jobs, dispatching, and in-memory stores; EF Core and vNext persistence packages live alongside the core. |
| Workflow API | [Elsa.Workflows.Api](../../src/modules/Elsa.Workflows.Api) and [Elsa.Api.Common](../../src/common/Elsa.Api.Common) | FastEndpoints registration, workflow endpoints, real-time workflow updates, API serialization. |
| Expression languages | [Elsa.Expressions](../../src/modules/Elsa.Expressions), [CSharp](../../src/modules/Elsa.Expressions.CSharp), [JavaScript](../../src/modules/Elsa.Expressions.JavaScript), [JavaScript.Libraries](../../src/modules/Elsa.Expressions.JavaScript.Libraries), [Python](../../src/modules/Elsa.Expressions.Python), [Liquid](../../src/modules/Elsa.Expressions.Liquid), [Elsa.Dsl.ElsaScript](../../src/modules/Elsa.Dsl.ElsaScript) | Expression evaluation and language-specific activities/descriptors; optional Lodash, Lodash FP, and Moment add-ons; ElsaScript DSL compiler and materializer for `.elsa` source files. |
| Transport/activity packages | [Elsa.Http](../../src/modules/Elsa.Http), [Elsa.Http.Webhooks](../../src/modules/Elsa.Http.Webhooks), [Elsa.Scheduling](../../src/modules/Elsa.Scheduling), [Elsa.Resilience](../../src/modules/Elsa.Resilience), [Elsa.Resilience.Core](../../src/modules/Elsa.Resilience.Core) | HTTP triggers and calls, outbound webhook sinks and activity-driven webhook sources (`WebhooksFeature`), scheduled triggers, resilience strategies and core resilience contracts. |
| BPMN | [Elsa.Bpmn](../../src/modules/Elsa.Bpmn), [Elsa.Bpmn.Interchange](../../src/modules/Elsa.Bpmn.Interchange) | BPMN 2.0 process execution: `BpmnProcess` scope activity, work ledger, scope signals; and the `elsa:` XML interchange format that binds BPMN document elements to Elsa activities. See [bpmn-workflows.md](bpmn-workflows.md). |
| Workflow providers | [Elsa.WorkflowProviders.BlobStorage](../../src/modules/Elsa.WorkflowProviders.BlobStorage), [Elsa.WorkflowProviders.BlobStorage.ElsaScript](../../src/modules/Elsa.WorkflowProviders.BlobStorage.ElsaScript) | Blob-storage-backed workflow definition providers; the `ElsaScript` variant loads `.elsa` files from blob storage. |
| Persistence (EF Core) | [Elsa.Persistence.EFCore](../../src/modules/Elsa.Persistence.EFCore), provider packages under `Elsa.Persistence.EFCore.*`, and structured-log persistence packages | EF Core stores and provider-specific configuration/migrations. |
| Persistence vNext | [Elsa.Persistence.VNext](../../src/modules/Elsa.Persistence.VNext), [Extensions](../../src/modules/Elsa.Persistence.VNext.Extensions), [Runtime](../../src/modules/Elsa.Persistence.VNext.Runtime), [Relational](../../src/modules/Elsa.Persistence.VNext.Relational), [Sqlite](../../src/modules/Elsa.Persistence.VNext.Sqlite), [PostgreSql](../../src/modules/Elsa.Persistence.VNext.PostgreSql), [SqlServer](../../src/modules/Elsa.Persistence.VNext.SqlServer), [MongoDb](../../src/modules/Elsa.Persistence.VNext.MongoDb) | Next-generation provider-neutral persistence: module-owned storage manifests, portable document/index store, schema versioning, and physicalization for relational and document databases. |
| Key-value store | [Elsa.KeyValues](../../src/modules/Elsa.KeyValues) | Generic key-value storage (`IKeyValueStore`) with a default in-memory backing store; used by other modules for ephemeral or cross-request state. |
| Caching | [Elsa.Caching](../../src/modules/Elsa.Caching) | `ICacheManager` and `IChangeTokenSignaler`; provides memory-cache helpers and signal-based cache invalidation used internally by other Elsa modules. |
| Security and tenancy | [Elsa.Identity](../../src/modules/Elsa.Identity), [Elsa.Tenants](../../src/modules/Elsa.Tenants), [Elsa.Tenants.AspNetCore](../../src/modules/Elsa.Tenants.AspNetCore), [Elsa.SasTokens](../../src/modules/Elsa.SasTokens) | Users, applications, roles, API keys, tenants, tenant-aware routing, SAS tokens. |
| External authentication | [Elsa.ExternalAuthentication](../../src/modules/Elsa.ExternalAuthentication), [Elsa.ExternalAuthentication.OpenIdConnect](../../src/modules/Elsa.ExternalAuthentication.OpenIdConnect), [Elsa.ExternalAuthentication.Secrets](../../src/modules/Elsa.ExternalAuthentication.Secrets), and EF Core provider packages (`Sqlite`, `SqlServer`, `PostgreSql`, `MySql`, `Oracle`) | Server-brokered external identity providers: Identity Provider Connections, OpenID Connect adapter, linked identity resolution, configurable unlinked-identity policies, Elsa credential issuance, and EF Core persistence. See [specs/012-external-authentication/spec.md](../specs/012-external-authentication/spec.md). |
| Secrets | [Elsa.Secrets](../../src/modules/Elsa.Secrets), [Elsa.Secrets.Persistence.EFCore](../../src/modules/Elsa.Secrets.Persistence.EFCore), [Elsa.Secrets.Persistence.VNext](../../src/modules/Elsa.Secrets.Persistence.VNext), [Elsa.Secrets.JavaScript](../../src/modules/Elsa.Secrets.JavaScript) | Named secrets with pluggable stores, extensible secret types (text, RSA key, X.509 certificate), versioning, rotation, revocation, secret resolver, management endpoints, EF Core and vNext persistence, and JavaScript expression access. |
| Diagnostics | [Elsa.Diagnostics.StructuredLogs](../../src/modules/Elsa.Diagnostics.StructuredLogs), [Relational](../../src/modules/Elsa.Diagnostics.StructuredLogs.Persistence.Relational), [Sqlite](../../src/modules/Elsa.Diagnostics.StructuredLogs.Persistence.Sqlite), [StructuredLogs.Dashboard](../../src/modules/Elsa.Diagnostics.StructuredLogs.Dashboard), [Elsa.Diagnostics.ConsoleLogs](../../src/modules/Elsa.Diagnostics.ConsoleLogs), [ConsoleLogs.Dashboard](../../src/modules/Elsa.Diagnostics.ConsoleLogs.Dashboard), [Elsa.Diagnostics.OpenTelemetry](../../src/modules/Elsa.Diagnostics.OpenTelemetry) | Structured `ILogger` capture, raw console capture, live feed, REST/SignalR endpoints, in-memory and SQLite storage; OTLP ingestion backend with trace/metric/log storage, query APIs, and live streaming. Dashboard shell feature packages expose these surfaces in modular Studio hosts. |
| User Tasks | [Elsa.UserTasks](../../src/modules/Elsa.UserTasks), EF Core provider packages (`Elsa.UserTasks.Persistence.EFCore.*`), [Elsa.UserTasks.Persistence.VNext](../../src/modules/Elsa.UserTasks.Persistence.VNext) | Identity-neutral durable human-task module: workflow pause/resume for human decisions, a secure task queue, typed outcomes, participant references independent of `Elsa.Identity`. See [Core User Tasks specification](../specs/013-user-tasks/spec.md). |
| Connections | [Elsa.Connections](../../src/modules/Elsa.Connections), [Elsa.Connections.Credentials.Persistence.EFCore](../../src/modules/Elsa.Connections.Credentials.Persistence.EFCore), [PostgreSql](../../src/modules/Elsa.Connections.Credentials.Persistence.EFCore.PostgreSql), [Sqlite](../../src/modules/Elsa.Connections.Credentials.Persistence.EFCore.Sqlite), [Elsa.Connections.Credentials.Workflows](../../src/modules/Elsa.Connections.Credentials.Workflows) | Outbound connector credential lifecycle: use authorizer, metadata inspector, lifecycle service, background credential resolution, reconciliation worker, credential binding store, and workflow-level credential access. See [integration credential lifecycle ADR](../../../docs/adr/2026-09-23-integration-credential-lifecycle.md). |
| Shells and modular hosting | [Elsa.Shells.Api](../../src/modules/Elsa.Shells.Api), [Elsa.Platform.Integration](../../src/modules/Elsa.Platform.Integration), CShells-facing shell feature classes throughout modules | Runtime-configurable feature loading for modular hosts. `Elsa.Platform.Integration` is a shell-only feature that polls Elsa Platform deployment commands and applies Loom recipe artifacts to the running Elsa instance. |
| Labels | [Elsa.Labels](../../src/modules/Elsa.Labels), EF Core slice in [Elsa.Persistence.EFCore/Modules/Labels](../../src/modules/Elsa.Persistence.EFCore/Modules/Labels) | Labels for workflow definitions: `ILabelStore` and `IWorkflowDefinitionLabelStore` contracts, in-memory stores, label and workflow-definition-label endpoints, and EF Core persistence. |
| Operational dashboard | [Elsa.Dashboard.Abstractions](../../src/modules/Elsa.Dashboard.Abstractions), [Elsa.Dashboard.Api](../../src/modules/Elsa.Dashboard.Api) | `IDashboardContributor` abstraction for pluggable overview sections, findings, trends, recent activity, and hotspots; read-only aggregate endpoints for the Studio operational dashboard. |
| Application clustering | [Elsa.Hosting.Management](../../src/modules/Elsa.Hosting.Management) | Application instance naming, heartbeat-based cluster membership, and instance-aware hosted service support for multi-node deployments. |
| AI / Weaver | [Elsa.AI.Abstractions](../../src/modules/Elsa.AI.Abstractions), [Elsa.AI.Copilot](../../src/modules/Elsa.AI.Copilot), [Elsa.AI.Host](../../src/modules/Elsa.AI.Host), [Elsa.AI.Persistence.EFCore](../../src/modules/Elsa.AI.Persistence.EFCore), and EF Core provider packages (`Sqlite`, `SqlServer`, `PostgreSql`, `MySql`, `Oracle`) | Weaver AI copilot: streaming chat, context resolution, reviewable proposals, audit, and provider abstraction for AI-assisted workflow authoring; EF Core persistence with provider-specific packages. |

## Reference Hosts

- [Elsa.Server.Web](../../src/apps/Elsa.Server.Web) is the most useful all-up ASP.NET Core sample. Its [Program.cs](../../src/apps/Elsa.Server.Web/Program.cs) shows typical module composition with identity, EF Core SQLite, runtime, management, HTTP, scheduling, scripting, multitenancy, and optional structured logs.
- [Elsa.ServerAndStudio.Web](../../../studio/src/hosts/Elsa.ServerAndStudio.Web) is the same-process Server API + Studio Blazor Server host used by `docker/ElsaServerAndStudio.Dockerfile` (`elsaworkflows/elsa-server-and-studio-v3`).
- [Elsa.ModularServer.Web](../../src/apps/Elsa.ModularServer.Web) demonstrates modular package loading through Nuplane and shell features.
- [Elsa.Server.LoadBalancer](../../src/apps/Elsa.Server.LoadBalancer) is a load-balancer host.
- [Elsa.SamplePackage](../../src/apps/Elsa.SamplePackage) is a minimal package-style feature sample.

## Build And Package Files

- [Directory.Build.props](../../../Directory.Build.props) contains shared MSBuild settings.
- [core/src/Directory.Build.props](../../src/Directory.Build.props) multi-targets source packages for `net8.0`, `net9.0`, and `net10.0`.
- [Directory.Packages.props](../../../Directory.Packages.props) centrally manages package versions, including conditional versions for .NET 8/9 versus .NET 10.
- [build/Build.cs](../../../build/Build.cs) defines the NUKE build, test, and package targets.

## How To Find Code Fast

Use the feature class first. Most modules have a `Features/*Feature.cs` and often a parallel `ShellFeatures/*Feature.cs`. The feature class tells you what the module registers and what other features it depends on. After that, follow contracts and service registrations into implementation files.

Good first searches:

```bash
rg "class .*Feature" core/src/modules core/src/common
rg "interface I.*Store" core/src/modules
rg "AddScoped|AddSingleton|TryAdd" core/src/modules/Elsa.Workflows.Runtime/Features
rg "Get\\(|Post\\(|Delete\\(" core/src/modules/Elsa.Workflows.Api/Endpoints
```
