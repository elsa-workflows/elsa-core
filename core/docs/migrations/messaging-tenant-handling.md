# Tenant handling in the messaging adapters

The MQTT, Azure Service Bus, Kafka and Rebus adapters now deliver each message as the tenant that owns it when one host serves several tenants. Messages that used to be dropped, or that ran as another tenant, now reach their owner.

This applies to Elsa 3.12 and later. Hosts with tenancy enabled (`UseTenants`, which sets `TenantsOptions.IsEnabled`) are affected. Hosts without tenancy keep their previous behavior and need no changes.

## MQTT

**Action required before upgrading.** With tenancy enabled, MQTT delivers a message only to the tenant that owns its topic. Messages on unmapped topics are dropped, even when each tenant uses its own topics. Elsa logs a warning at most once every 30 seconds per connection.

Map each topic filter to a tenant ID in code:

```csharp
elsa.UseMqtt(mqtt =>
{
    mqtt.ConfigureOptions = options =>
    {
        options.TopicTenantMappings["tenant-a/#"] = "tenant-a";
        options.TopicTenantMappings["shared-host/#"] = ""; // The default tenant.
    };
});
```

- Keys are MQTT topic filters and accept the `+` and `#` wildcards. Matching is case-sensitive.
- The default tenant needs a mapping too. Use an empty string (`""`) as its ID.
- One mapping applies to every MQTT connection on the host.
- A message is dropped when matching mappings name different tenants, or when a mapping names `*`.
- The feature doesn't read these options from configuration. If you bind them yourself, note that .NET configuration keys are case-insensitive and can't contain `:`.

### Optional: deliver to the only listener

`MqttOptions.AllowUnmappedSoleListener = true` (default `false`) delivers a message on an unmapped topic when exactly one tenant is listening to it. Set it in code, like the mappings.

Use this with care. A tenant listening on a broad filter such as `#` then receives traffic meant for another tenant whenever that tenant has nothing listening, for example between two waits or during startup.

This option doesn't deliver to a trigger of a tenant-agnostic (`*`) definition on an unmapped topic. Those triggers always need a mapping.

### Shared definitions

A trigger of a tenant-agnostic definition starts a workflow for the mapped owner, provided that tenant is active and doesn't override the definition with its own.

## Azure Service Bus

Give each tenant its own queue or subscription.

- The first tenant to start listening on a queue or subscription owns it. Other tenants' triggers and bookmarks on the same one are skipped, and Elsa logs an error naming both tenants. The host still starts.
- A trigger of a shared definition, such as a code-first workflow, also serves only the first tenant. Expect that error at startup for each additional tenant.
- Elsa doesn't read the tenant from message properties.
- If your own code calls `IWorkerManager.StartWorkerAsync`, call it inside the owning tenant's context. Outside one, the queue is claimed for the default tenant. A call for a queue owned by another tenant throws an `InvalidOperationException`.
- A worker keeps its owner until the host restarts, even if that tenant is deactivated.

## Kafka

- **Producers must send the tenant header.** Bookmarks of a named tenant now resume only when the message's tenant header matches, as triggers already required. The header is `Tenant` by default (`KafkaOptions.TenantHeaderKey`). Messages without it no longer reach those bookmarks.
- **`ProduceMessage` now adds the header** when it runs for a named tenant. Other systems that consume these messages will see the new header.

### Default tenant

Triggers and bookmarks of the default tenant still accept messages whatever tenant header they carry. To limit them to messages with no header or an empty one:

```csharp
kafka.ConfigureOptions(options => options.RequireEmptyTenantHeaderForDefaultBindings = true);
```

The default is `false`.

### Shared definitions

A trigger of a tenant-agnostic definition starts a workflow for the active tenant named in the header. A missing or empty header selects the default tenant, if that tenant is active. The message is skipped when the tenant is unknown or inactive, or when it overrides the definition with its own.

## Rebus

No configuration is needed. Elsa adds a `TenantId` header to messages sent for a named tenant and restores that tenant when the message is handled.

- Messages queued before the upgrade carry no tenant and are handled as before. Drain the queues before upgrading where you can.
- A message that names a tenant which no longer exists now fails instead of running as the default tenant.
