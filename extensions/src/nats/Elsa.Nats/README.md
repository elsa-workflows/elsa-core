# NATS Extension

This package extends Elsa Workflows with support for [NATS](https://nats.io/).
It introduces activities for publishing messages, sending requests and awaiting replies,
and reacting to messages received on NATS subjects. It uses the official
[NATS.Net](https://github.com/nats-io/nats.net) client library (version 2.x).

## Installation

```bash
dotnet add package Elsa.Nats
```

## Configuration

Register the extension in your application startup:

```csharp
using Elsa.Extensions;
using Elsa.Nats.Extensions;
using Elsa.Nats.Options;

services.AddElsa(elsa =>
{
    elsa.UseNats(nats =>
    {
        nats.ConfigureOptions = options =>
        {
            options.AddDefaultConnection(new NatsConnectionOptions
            {
                Url = configuration.GetValue<string>("Nats:Url") ?? "nats://localhost:4222",
                Username = configuration.GetValue<string>("Nats:Username"),
                Password = configuration.GetValue<string>("Nats:Password"),
            });

            // Additional named connections can be registered with AddConnection(name, options).
        };
    });
});
```

A connection named `Default` is used when an activity does not specify a connection name.
Use a `tls://` URL for TLS connections.

## Activities

### NATS Message Received

A trigger activity that starts (or, when placed mid-workflow, resumes) a workflow when a
message arrives on one or more NATS subject patterns. Supports the NATS `*` single-token
wildcard and `>` multi-token wildcard (matches one or more tokens, last token only).
The optional queue group joins a load-balanced subscriber group.

Outputs the received `NatsMessage` (`Subject`, `Message`, `ReplyTo`, `Headers`) and sets
the activity result to the message payload. To reply to a request, publish to the
message's `ReplyTo` subject with the Publish activity.

### Publish NATS message

Publishes a text message to a subject (wildcards are not allowed when publishing),
optionally with headers and a reply-to subject.

Outcomes: `Success` / `Failure` (also reflected in the `bool` result).

### Request NATS message

Sends a request to a subject and awaits the reply on an auto-generated inbox subject.
The reply is exposed as the result and via the `Response` output. Completes with the
`Failure` outcome when the subject is invalid, there are no responders, or the optional
timeout expires.

## Notes

- Payloads are treated as UTF-8 text, matching the MQTT extension.
- Core NATS pub/sub is used; messages are not persisted by the server. JetStream is not
  included.
- The NATS client reconnects and restores subscriptions automatically after a dropped
  connection.
- Overlapping subject patterns are deduplicated at the subscription level so each message
  is dispatched to a workflow only once per matching activity instance.
