# Spike: Rebus vs Wolverine for Elsa 3 distributed dispatch

Throwaway evaluation of Rebus and Wolverine as MassTransit replacements for Elsa 3
distributed dispatch over RabbitMQ. Branch only; not packable; `net10.0`.

**Branch:** `engineer/spike-dispatch-rebus-wolverine`  
**Evaluated at:** `19487b13a8d42ff617f23bcb6f4542e3963d7b69`  
**Decision (2026-12-04):** Rebus chosen to replace MassTransit for distributed dispatch. This branch is kept as reference and is not merged; the production adapter is a separate PR on main.

Delivery is **at-least-once**. The bus does not collapse duplicates. Elsa
instance/bookmark idempotency owns that. Cases 1, 2 and 4 assert the handler runs
exactly once when no node fails. Case 8 asserts redelivery and completion after a
node is stopped mid-handler.

## Test results

Contract suite: `Elsa.Dispatch.Spike.Tests` against one RabbitMQ Testcontainer and
two in-process Elsa nodes. 18 tests, all passed in this environment
(`TESTCONTAINERS_RYUK_DISABLED=true`).

| Case | Behaviour | Rebus | Wolverine |
| --- | --- | --- | --- |
| 1 | `IWorkflowDispatcher` definition + instance run once when no node fails | pass | pass |
| 2 | `IStimulusDispatcher` bookmark once when no node fails | pass | pass |
| 3 | Cancellation reaches the instance owner from the other node | pass | pass |
| 4 | `IAlterationJobDispatcher` once when no node fails | pass | pass |
| 5 | Change-token fan-out to both nodes; restart does not replay | pass | pass |
| 6 | Definition published on A refreshes B's registry | pass | pass |
| 7 | Tenant header round-trips; unknown tenant is not retried | pass | pass |
| 8 | Node stopped mid-handler: message is redelivered and work completes | pass | pass |

Extra (not one of the eight): throwing handler is retried `RetryCount` times then
lands on the named error queue — pass on both.

## Adapter size

LOC is raw line count of C# in the adapter project, excluding tests and `obj/`:
`find <dir> -name '*.cs' -not -path '*/obj/*' | xargs cat | wc -l`.
Public types counted with `grep -E '^\s*public (sealed |static |abstract |partial |record |readonly )*(class|record|interface|struct|enum) '`.

| Adapter | LOC | Public types (spike, not a 3.x API) |
| --- | --- | --- |
| Rebus | 587 | 29: Feature, options, header names, bus key, module extension, 5 dispatcher/publisher types, notification handler, tenant scope, unknown-tenant exception + fail-fast checker, 7 Elsa-named messages, 7 handlers, ambient broadcast flag |
| Wolverine | 475 | 27: Feature, options, header names, module extension, 5 dispatcher/publisher types, notification handler, tenant scope, unknown-tenant exception, 7 Elsa-named messages, 7 handlers |

## Codegen and scanning

**Rebus:** no assembly scanning. Handlers registered with `AddRebusHandler<T>()`.
Two buses (competing work queue + exclusive auto-delete broadcast queue). Type-based
routing maps work messages to the work queue. Broadcast uses `Subscribe<T>` on bus
create.

**Wolverine:** no assembly scanning. `ExtensionDiscovery.ManualOnly`,
`DisableConventionalDiscovery()`, each handler `IncludeType<T>()`.
`TypeLoadMode.Dynamic` is accepted because this is a library feature, not a host
`Program`. That requires package `WolverineFx.RuntimeCompilation` and
`opts.UseRuntimeCompilation()` (JasperFx GH-2876). Without it, in-process hosts
fail at start (`IAssemblyGenerator` missing). `GeneratedNamespace` must be a legal
C# identifier; a hyphen in `NodeId` produced a host that started but never handled
messages.

## Per-shell friction

Elsa shells only start root hosted services. MassTransit already needs a shell
lifecycle hook for the same reason.

- **Rebus:** two `IBus` hosted runtimes per node (work + broadcast). Same shell
  hook MassTransit needs. No Roslyn. Queue names must be tenant-prefixed if shells
  share a broker.
- **Wolverine:** one `AddWolverine` hosted runtime per node, plus Roslyn compile at
  start. `ServiceName` and `GeneratedNamespace` must be unique per shell. Default
  RabbitMQ DLQ is globally named `wolverine-dead-letter-queue`; two hosts that
  point it at different error queues fail with `PRECONDITION_FAILED`. This adapter
  disables that default and names the DLQ per `ErrorQueueName`.

## Library limitations (observed)

**Rebus**

- Default in-mem `IErrorTracker` is per bus instance. Competing consumers on two
  nodes over-retry (this run: 5 deliveries with `maxDeliveryAttempts: 3`). The
  spike uses a process-wide tracker so the in-process two-node tests see exactly
  `RetryCount+1`. That tracker is only valid within one process; across machines
  the effective bound is up to `RetryCount × nodes`. The production adapter should
  rely on broker-side limits (RabbitMQ quorum `x-delivery-limit`, ASB
  `MaxDeliveryCount`) instead of an Elsa tracker, or document that bound.
- Tenant restore must `PushContext` on the handler's `ExecutionContext`. The
  pipeline step resolves the tenant (`ConfigureAwait(false)`), pushes it, then
  awaits `next()` in the same method so the handler inherits it. Pushing from a
  separate awaited helper left the handler on a context that never received the
  tenant.

**Wolverine**

- Dynamic codegen is not optional for a library feature.
- `GeneratedNamespace` is a C# namespace, not a free-form id.
- Default DLQ name is process-global on the broker.
- `Envelope.TenantId` is a first-class property; a header named `TenantId` /
  `tenant-id` is promoted out of `Envelope.Headers`. Restore from
  `envelope.TenantId` as well as headers.
- Same `ExecutionContext` tenant-push caveat as Rebus.

**Both**

- At-least-once only. Duplicate collapsing is Elsa's.
- Unknown tenant is fail-fast to the named error queue (Rebus `IFailFastChecker`,
  Wolverine `OnException<UnknownTenantException>().MoveToErrorQueue()`).
- Retry count and error queue are explicit; library defaults are not used.

## Licenses

| Package | License |
| --- | --- |
| Rebus 8.11.0 | MIT |
| Rebus.RabbitMq 11.0.0 | MIT |
| Rebus.ServiceProvider 10.8.0 | MIT |
| WolverineFx 6.67.0 | Apache-2.0 |
| WolverineFx.RabbitMQ 6.67.0 | Apache-2.0 |
| WolverineFx.RuntimeCompilation 6.67.0 | Apache-2.0 |

Paid JasperFx add-ons were not used.

## Recommendation

**Rebus** is the better MassTransit replacement for Elsa 3 distributed dispatch.

It maps cleanly onto the existing competing-work vs fan-out-broadcast topology,
stays a library (no Roslyn, no generated namespaces, no global DLQ name), and is
MIT. The shared error-tracker gap is real but bounded and documented. Wolverine is
smaller in adapter LOC and has a first-class `Envelope.TenantId`, but the library
shape fights Elsa's per-shell composition: runtime compilation, identifier-safe
generated namespaces, and a broker-global default DLQ.

Follow-up (decided 2026-12-04): a Rebus adapter on main for 3.12 (RabbitMQ and
Azure Service Bus), after the shell lifecycle hook lands, with broker-side retry
limits. MassTransit 8 stays supported for the rest of Elsa 3.

## Unverified

- Multi-machine Rebus retry counts without a shared `IErrorTracker` (only
  in-process two-node competing consumers were measured).
- Elsa tenant shells (tests used two `IHost`s, not `ITenant` shells).
- `TypeLoadMode.Static` + `wolverine codegen write` against a real host `Program`.
- Throughput, latency, or payload size vs MassTransit.
- RabbitMQ quorum queues / RabbitMQ 4 `x-delivery-limit`.
- Rebus second-level retries.
- CI Docker: this VM had Docker installed during the spike; CI images may differ.
- Production `AddElsa` notification path for `WorkflowDefinitionPublished` (tests
  publish the adapter wire message so Elsa's `IndexTriggers` does not run).
