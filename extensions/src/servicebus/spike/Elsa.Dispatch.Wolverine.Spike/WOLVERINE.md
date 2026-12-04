# Wolverine discovery and codegen notes (spike)

This adapter does **not** use assembly scanning for handlers.

Configured in `WolverineDispatchFeature.ConfigureWolverine`:

- `services.AddWolverine(ExtensionDiscovery.ManualOnly, …)` — no `IWolverineExtension` host-level discovery.
- `opts.Discovery.DisableConventionalDiscovery()` — no `*Handler` naming scan of the application assembly.
- Each handler is registered with `IncludeType<T>()`.
- `opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Dynamic` is **accepted**, not disabled.
- `opts.UseRuntimeCompilation()` plus package `WolverineFx.RuntimeCompilation` — Dynamic mode requires `IAssemblyGenerator` (JasperFx GH-2876). Without the package, two in-process hosts fail at start.

## Why Dynamic codegen was accepted

`TypeLoadMode.Static` requires pre-generated handler adapters compiled into the **application** assembly. This feature is a library used from Elsa's `IModule.Apply()` / per-shell `IServiceCollection`. There is no single host `Program` assembly to run `wolverine codegen write` against when shells (or two test nodes) are composed at runtime.

Dynamic mode uses Roslyn at process start (`UseRuntimeCompilation`). That is the friction with Elsa's per-shell / per-tenant feature registration:

1. Each shell that calls `AddWolverine` is a separate Wolverine runtime (hosted service). The ASP.NET host only starts **root** hosted services; MassTransit already needed a shell lifecycle handler for the same reason. Wolverine would need the same.
2. Two shells in one process both compile handlers. `ServiceName` and `GeneratedNamespace` are unique per node here so the two test hosts do not collide. `GeneratedNamespace` must be a legal C# identifier (`NodeId` hyphens sanitized); a hyphen in the namespace silently yields a host that starts but never handles messages.
3. Tenant shells would need the same uniqueness **and** tenant-prefixed queue names, or they compete for the same work queue across tenants.
4. `ApplicationAssembly` is forced to this adapter assembly so the test host assembly is not scanned for handlers.
5. The default RabbitMQ dead-letter queue is named `wolverine-dead-letter-queue`. Two hosts that point it at different error queues fail with PRECONDITION_FAILED. This adapter disables that default and names the DLQ per `ErrorQueueName`.

Paid JasperFx add-ons were not used. WolverineFx 6.67.0 is Apache-2.0.
