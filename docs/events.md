---
layout: doc
title: Event Bus
description: Publish and subscribe to events between the aio-mcp CLI host and plugins using IPluginContext.Events and AioEventBus.Shared.
permalink: /events/
---

# Event Bus

Plugins communicate through a shared, in-process event bus owned by the `aio-mcp` CLI runtime.

Every plugin receives the same bus instance through `IPluginContext.Events`. The same bus is also available as `AioEventBus.Shared` for code that runs outside a plugin context.

```csharp
using AIO.Sdk.Eventing;

IEventBus bus = context.Events;
await bus.PublishAsync(new PluginLifecycleEvent
{
    SourcePluginId = context.PluginId,
    PluginId = record.PluginId,
    Status = "installed"
}, cancellationToken);
```

## Define an event

Derive from `AioEvent` and give the event a stable `EventType`:

```csharp
using AIO.Sdk.Eventing;

public sealed record OrderPlacedEvent : AioEvent
{
    public override string EventType => "order.placed";

    public required string OrderId { get; init; }
    public decimal Total { get; init; }
}
```

Every event carries these fields from `IAioEvent`:

| Field | Meaning |
|---|---|
| `EventId` | Unique identifier for this event instance. |
| `EventType` | Stable type name, such as `order.placed`. |
| `Version` | Payload contract version. Start at `1.0`. |
| `SourcePluginId` | Plugin that published the event. |
| `Timestamp` | Creation time in UTC. |
| `CorrelationId` | Optional link to a request or operation. |

Keep event types stable once published. Add new properties instead of removing or renaming existing ones, and bump `Version` when the meaning of a payload changes.

## Subscribe

Subscriptions are usually created during plugin initialisation and disposed during deactivation:

```csharp
using AIO.Sdk;
using AIO.Sdk.Eventing;

public sealed class AcmePlugin : IAioPlugin, IAioPluginLifecycle
{
    private IDisposable? _subscription;

    public void Configure(IPluginBuilder builder)
    {
        // Register contributions.
    }

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken)
    {
        _subscription = context.Events.Subscribe<OrderPlacedEvent>(async (evt, cancellationToken) =>
        {
            context.Logger.Info($"Order {evt.OrderId} placed.");
            await Task.CompletedTask;
        });
        return Task.CompletedTask;
    }

    public Task ActivateAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }
}
```

You can also implement `IEventHandler<TEvent>`:

```csharp
public sealed class OrderPlacedHandler : IEventHandler<OrderPlacedEvent>
{
    public Task HandleAsync(OrderPlacedEvent evt, CancellationToken cancellationToken)
    {
        Console.WriteLine(evt.OrderId);
        return Task.CompletedTask;
    }
}

using var subscription = context.Events.Subscribe(new OrderPlacedHandler());
```

## Publish from a capability

Handlers receive the plugin context as `invocation.Services`. Publish through it so the event goes to the host's shared bus:

```csharp
await invocation.Services.Events.PublishAsync(new OrderPlacedEvent
{
    SourcePluginId = invocation.Services.PluginId,
    OrderId = "order-123",
    Total = 42.50m
}, cancellationToken);
```

## Semantics

- **Ordering:** subscribers run sequentially, in subscription order.
- **Failures:** one failing subscriber does not stop delivery to the rest. After delivery, `PublishAsync` throws an `AggregateException` containing the failures. Host lifecycle publication logs and swallows subscriber failures so they cannot block activation or shutdown.
- **Cancellation:** cancelling the publish token stops delivery and surfaces `OperationCanceledException`.
- **Snapshots:** a publication uses the subscriber list from when it started. Disposing a subscription mid-publication does not affect the in-flight delivery.
- **No replay:** events are delivered only to subscriptions that exist when publication starts. Subscribe during initialisation if you need lifecycle or early events.
- **Notifications, not transactions:** publication means the event was delivered — not that subscribers completed any work. If an operation must wait for validation or enrichment, call that capability or service directly instead of relying on an event.

## Events published by the host

The CLI publishes `PluginLifecycleEvent` (`plugin.lifecycle`) for:

| Status | When |
|---|---|
| `activated` | A plugin finished loading and its contributions were registered. |
| `deactivated` | A plugin was deactivated during shutdown. |
| `installed` | `aio-mcp install` copied a plugin locally. |
| `failed` | A plugin failed validation or loading. Includes `ErrorCode` and `Error`. |

Subscribe to watch other plugins come and go:

```csharp
using var subscription = context.Events.Subscribe<PluginLifecycleEvent>((evt, ct) =>
{
    context.Logger.Info($"{evt.PluginId} is now {evt.Status}.");
    return Task.CompletedTask;
});
```

## Domain events

Generic bus contracts live in `AIO.Sdk.Eventing`. Domain-specific events live with the plugin that defines them, in that plugin's SDK.

For example, Code Intelligence publishes `CodeGenerationEvent` (`code.generation`) from `Aio.Plugins.CodeIntelligence.Sdk.Eventing` after generating or modifying source:

```csharp
using Aio.Plugins.CodeIntelligence.Sdk.Eventing;

using var subscription = context.Events.Subscribe<CodeGenerationEvent>(async (evt, ct) =>
{
    await context.Storage.WriteTextAsync(
        "code-generation.log",
        $"{evt.OperationId}: {evt.FilePath}\n",
        ct);
});
```

## Type identity across plugins

Event types cross plugin boundaries, so their contract assemblies need a single identity in the host process. The host always shares `AIO.Sdk` with plugins. Other contract assemblies whose simple name ends in `.Sdk` are also unified by the host, so a publisher and a subscriber in different plugins use the same event type.

Define shared events in an SDK or contract assembly. Do not give each plugin its own private copy of an event type other plugins need to publish or subscribe to.

## Isolated buses and testing

For tests or independent components, create a private bus instead of using the shared one:

```csharp
var bus = new InMemoryEventBus();
using var subscription = bus.Subscribe<OrderPlacedEvent>((evt, ct) => Task.CompletedTask);
await bus.PublishAsync(new OrderPlacedEvent { OrderId = "order-1" });
```

An isolated bus only delivers events published to that instance. It does not communicate with the `aio-mcp` CLI host or other plugins.
