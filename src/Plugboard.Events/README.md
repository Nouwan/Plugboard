# Plugboard.Events

> **Not finished.** Only the Setup section is written. The rest is an outline of what still has to be added, tracked in issue #32. This file is not linked from the main README until it is complete.

## Setup

Events are wired with two calls: one from the library, one generated for your project.

```csharp
using Acme.Shop; // the root namespace of the project, where the generated methods live

builder.Services.AddDbContextFactory<ShopContext>(options => options.UseNpgsql(connectionString));

builder.Services
    .AddPlugboardEvents<ShopContext>()
    .AddEvents();
```

### `AddPlugboardEvents<TContext>()`

Adds the event system itself: the queue, the publisher and the background service that keeps deliveries moving. Call it once per host. `TContext` is the context that owns the event tables, so it implements `IEventStoreContext` and its migrations create them. It has to be registered with `AddDbContextFactory`.

```csharp
public sealed class ShopContext(DbContextOptions<ShopContext> options)
    : DbContext(options), IEventStoreContext, IPublishingContext
{
    public DbSet<EventDelivery> EventQueue => Set<EventDelivery>();
    public DbSet<DeadLetter> DeadLetters => Set<DeadLetter>();
    public DbSet<QueueNode> QueueNodes => Set<QueueNode>();
}
```

### `AddEvents()`

Generated in every project that has something to register. It registers what that project declares, and nothing else:

- every context that implements `IPublishingContext`, so saving it publishes its events;
- every `[Subscribe]` method.

The method is `internal` and lives in the project's root namespace. You can read it with go-to-definition. Calling it twice has no effect.

### Modules

A library that a host in another project should be able to register marks itself as a module:

```csharp
[assembly: PlugboardModule]            // Acme.Warehouse gets a public AddWarehouseEvents() instead of AddEvents()
[assembly: PlugboardModule("Stock")]   // or pick the name: AddStockEvents()
```

The attribute makes the generated method `public` and names it `Add{Name}Events()`, where `{Name}` is the last segment of the assembly name. Give it a name when two modules would otherwise get the same one.

The host then registers modules one by one, or all at once:

```csharp
builder.Services
    .AddPlugboardEvents<ShopContext>()
    .AddEvents()             // this project
    .AddWarehouseEvents();   // one module

builder.Services
    .AddPlugboardEvents<ShopContext>()
    .AddEventModules();      // this project and every referenced module
```

`AddEventModules()` is generated in the project that calls it. It contains one line per module, so go-to-definition shows exactly what is registered. A referenced project without `[assembly: PlugboardModule]` is not included.

### Other contexts that publish

A second context only needs `IPublishingContext`. It uses the same database as the event store context and leaves the event tables out of its own migrations.

```csharp
public sealed class WarehouseContext(DbContextOptions<WarehouseContext> options)
    : DbContext(options), IPublishingContext
{
    public DbSet<EventDelivery> EventQueue => Set<EventDelivery>();
}
```

## Outline of what is still to be written

Each point is one short paragraph or snippet, in the style of the Endpoints section of the main README.

1. **What it is**: define (durable) events, publish them from an EF Core context, subscribe handlers.
2. **Install**: `dotnet add package Plugboard.Events`.
3. **Events and publishing**: `[Event("name")]`, `IHaveEventOutbox`, `Events.Publish(...)`.
4. **Subscribing**: a `[Subscribe]` method taking a `SubscriptionsBuilder`, the handler signature, and the options on a subscription.
5. **Options**: `PlugboardEventsOptions`.
6. **Diagnostics**: table of `PB201`, `PB203`, `PB204`, `PB205`.
7. **Flows**: links to the documents in `docs/`.