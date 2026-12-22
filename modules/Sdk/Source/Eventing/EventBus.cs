namespace AIO.Sdk.Eventing;

/// <summary>
/// Metadata shared by all AIO plugin events.
/// </summary>
/// <example>
/// <code>
/// public sealed record OrderPlacedEvent : AioEvent
/// {
///     public required string OrderId { get; init; }
/// }
/// </code>
/// </example>
public interface IAioEvent
{
    /// <summary>
    /// Gets the unique event identifier.
    /// </summary>
    string EventId { get; }

    /// <summary>
    /// Gets the stable event type name.
    /// </summary>
    string EventType { get; }

    /// <summary>
    /// Gets the contract version for the event payload.
    /// </summary>
    string Version { get; }

    /// <summary>
    /// Gets the identifier of the plugin that published the event.
    /// </summary>
    string SourcePluginId { get; }

    /// <summary>
    /// Gets the time the event was created.
    /// </summary>
    DateTimeOffset Timestamp { get; }

    /// <summary>
    /// Gets the optional correlation identifier linking related events or operations.
    /// </summary>
    string? CorrelationId { get; }
}

/// <summary>
/// Base implementation of <see cref="IAioEvent"/>.
/// </summary>
/// <remarks>
/// Derived events should be sealed records with additional typed properties and a stable
/// <see cref="IAioEvent.EventType"/> value.
/// </remarks>
/// <example>
/// <code>
/// public sealed record OrderPlacedEvent : AioEvent
/// {
///     public override string EventType =&gt; "order.placed";
///     public required string OrderId { get; init; }
/// }
/// </code>
/// </example>
public abstract record AioEvent : IAioEvent
{
    /// <inheritdoc />
    public string EventId { get; init; } = Guid.NewGuid().ToString("N");

    /// <inheritdoc />
    public abstract string EventType { get; }

    /// <inheritdoc />
    public virtual string Version { get; init; } = "1.0";

    /// <inheritdoc />
    public string SourcePluginId { get; init; } = "";

    /// <inheritdoc />
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    /// <inheritdoc />
    public string? CorrelationId { get; init; }
}

/// <summary>
/// Published by the host when a plugin lifecycle transition occurs.
/// </summary>
/// <remarks>
/// <see cref="Status"/> is one of <c>activated</c>, <c>deactivated</c>, <c>installed</c>, or
/// <c>failed</c>. This is a generic host lifecycle event; domain-specific events such as code
/// generation belong to the plugin that defines them.
/// </remarks>
/// <example>
/// <code>
/// using var subscription = AioEventBus.Shared.Subscribe&lt;PluginLifecycleEvent&gt;((evt, ct) =&gt;
/// {
///     Console.WriteLine($"{evt.PluginId}: {evt.Status}");
///     return Task.CompletedTask;
/// });
/// </code>
/// </example>
public sealed record PluginLifecycleEvent : AioEvent
{
    /// <inheritdoc />
    public override string EventType => "plugin.lifecycle";

    /// <summary>
    /// Gets the plugin identifier whose lifecycle changed.
    /// </summary>
    public string PluginId { get; init; } = "";

    /// <summary>
    /// Gets the plugin version, when known.
    /// </summary>
    public string? PluginVersion { get; init; }

    /// <summary>
    /// Gets the lifecycle status: <c>activated</c>, <c>deactivated</c>, <c>installed</c>, or <c>failed</c>.
    /// </summary>
    public string Status { get; init; } = "";

    /// <summary>
    /// Gets a machine-readable error code for failed transitions.
    /// </summary>
    public string? ErrorCode { get; init; }

    /// <summary>
    /// Gets a human-readable error message for failed transitions.
    /// </summary>
    public string? Error { get; init; }
}

/// <summary>
/// Handles a typed event published on an <see cref="IEventBus"/>.
/// </summary>
/// <typeparam name="TEvent">The event type handled.</typeparam>
public interface IEventHandler<in TEvent>
    where TEvent : IAioEvent
{
    /// <summary>
    /// Handles one event.
    /// </summary>
    /// <param name="event">The event being delivered.</param>
    /// <param name="cancellationToken">A token that cancels handling.</param>
    /// <returns>A task that completes when handling finishes.</returns>
    Task HandleAsync(TEvent @event, CancellationToken cancellationToken);
}

/// <summary>
/// Publishes strongly typed events and accepts subscriptions.
/// </summary>
/// <remarks>
/// Implementations define ordering and failure behaviour. The in-process implementation delivered
/// through <see cref="AioEventBus.Shared"/> invokes subscribers sequentially in subscription order,
/// continues after subscriber failures, and then throws an <see cref="AggregateException"/> when
/// one or more handlers failed.
/// </remarks>
/// <example>
/// <code>
/// using var subscription = AioEventBus.Shared.Subscribe&lt;ExampleEvent&gt;(
///     async (evt, cancellationToken) =&gt;
///     {
///         await HandleAsync(evt, cancellationToken);
///     });
/// await AioEventBus.Shared.PublishAsync(evt, CancellationToken.None);
/// </code>
/// </example>
public interface IEventBus
{
    /// <summary>
    /// Publishes an event to all matching subscribers.
    /// </summary>
    /// <typeparam name="TEvent">The event type.</typeparam>
    /// <param name="event">The event to publish.</param>
    /// <param name="cancellationToken">A token that cancels publication.</param>
    /// <returns>A task that completes when delivery finishes.</returns>
    Task PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
        where TEvent : IAioEvent;

    /// <summary>
    /// Subscribes a handler to events of type <typeparamref name="TEvent"/>.
    /// </summary>
    /// <typeparam name="TEvent">The event type.</typeparam>
    /// <param name="handler">The delegate invoked for each event.</param>
    /// <returns>A subscription that stops delivery when disposed.</returns>
    IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler)
        where TEvent : IAioEvent;

    /// <summary>
    /// Subscribes a handler object to events of type <typeparamref name="TEvent"/>.
    /// </summary>
    /// <typeparam name="TEvent">The event type.</typeparam>
    /// <param name="handler">The handler invoked for each event.</param>
    /// <returns>A subscription that stops delivery when disposed.</returns>
    IDisposable Subscribe<TEvent>(IEventHandler<TEvent> handler)
        where TEvent : IAioEvent;
}

/// <summary>
/// Access point for the process-wide shared event bus.
/// </summary>
/// <remarks>
/// The host loads the SDK assembly once, so plugins in the same process share this bus. Plugins that
/// need isolated delivery should create their own <see cref="InMemoryEventBus"/>.
/// </remarks>
/// <example>
/// <code>
/// await AioEventBus.Shared.PublishAsync(evt, cancellationToken);
/// </code>
/// </example>
public static class AioEventBus
{
    /// <summary>
    /// Gets the shared in-process event bus.
    /// </summary>
    public static IEventBus Shared { get; } = new InMemoryEventBus();
}

/// <summary>
/// Thread-safe in-process event bus.
/// </summary>
/// <remarks>
/// Subscribers are invoked sequentially in subscription order. A failing subscriber does not prevent
/// delivery to the remaining subscribers; failures are collected and rethrown as an
/// <see cref="AggregateException"/> after delivery completes. Disposing a subscription removes it
/// from future publications; a publication already in progress uses the snapshot taken when it started.
/// </remarks>
/// <example>
/// <code>
/// var bus = new InMemoryEventBus();
/// using var sub = bus.Subscribe&lt;ExampleEvent&gt;((evt, ct) =&gt; Task.CompletedTask);
/// await bus.PublishAsync(new ExampleEvent { SourcePluginId = "demo" });
/// </code>
/// </example>
public sealed class InMemoryEventBus : IEventBus
{
    private readonly object _gate = new();
    private readonly Dictionary<Type, List<Func<object, CancellationToken, Task>>> _handlers = [];

    /// <inheritdoc />
    public async Task PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
        where TEvent : IAioEvent
    {
        ArgumentNullException.ThrowIfNull(@event);
        Func<object, CancellationToken, Task>[] snapshot;
        lock (_gate)
        {
            snapshot = _handlers.TryGetValue(typeof(TEvent), out var handlers)
                ? handlers.ToArray()
                : [];
        }

        List<Exception>? failures = null;
        foreach (var handler in snapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await handler(@event, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failures ??= [];
                failures.Add(ex);
            }
        }

        if (failures is { Count: > 0 })
        {
            throw new AggregateException(
                $"One or more subscribers failed while handling '{@event.EventType}'.",
                failures);
        }
    }

    /// <inheritdoc />
    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler)
        where TEvent : IAioEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        Func<object, CancellationToken, Task> wrapper = async (eventObject, cancellationToken) =>
            await handler((TEvent)eventObject, cancellationToken);
        return SubscribeCore(typeof(TEvent), wrapper);
    }

    /// <inheritdoc />
    public IDisposable Subscribe<TEvent>(IEventHandler<TEvent> handler)
        where TEvent : IAioEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Subscribe<TEvent>((eventObject, cancellationToken) => handler.HandleAsync(eventObject, cancellationToken));
    }

    private IDisposable SubscribeCore(Type eventType, Func<object, CancellationToken, Task> handler)
    {
        lock (_gate)
        {
            if (!_handlers.TryGetValue(eventType, out var handlers))
            {
                handlers = [];
                _handlers[eventType] = handlers;
            }

            handlers.Add(handler);
        }

        return new Subscription(this, eventType, handler);
    }

    private void Remove(Type eventType, Func<object, CancellationToken, Task> handler)
    {
        lock (_gate)
        {
            if (_handlers.TryGetValue(eventType, out var handlers))
            {
                handlers.Remove(handler);
                if (handlers.Count == 0)
                {
                    _handlers.Remove(eventType);
                }
            }
        }
    }

    private sealed class Subscription(InMemoryEventBus bus, Type eventType, Func<object, CancellationToken, Task> handler) : IDisposable
    {
        private int _disposed;

        /// <summary>
        /// Removes the subscription. Calling this method more than once is safe.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                bus.Remove(eventType, handler);
            }
        }
    }
}
