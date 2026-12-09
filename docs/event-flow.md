# Event flow: publishing

## Publishing from an entity (`entity.Events.Publish`)

```mermaid
flowchart TD
    start([SaveChanges called]) --> outbox{"Tracked entity with<br/>published events left?"}
    outbox -- no --> claim["Reserve for this host as many stored events<br/>as each subscription queue has room for"]
    outbox -- yes --> create["Create one queued event per subscription<br/>of the event"]
    create --> durable["Add the events of durable subscriptions<br/>to the change set"]
    durable --> outbox
    claim --> save[EF Core saves entities and events together]
    save --> saved{Saved?}
    saved -- no --> keep["Events stay on the entity<br/>for the next save"]
    keep --> done([End])
    saved -- yes --> transaction{"Inside a transaction<br/>of the caller?"}
    transaction -- no --> enqueue["Put the reserved and the not-durable events<br/>in the queue of their subscription"]
    transaction -- yes --> committed{Transaction committed?}
    committed -- yes --> enqueue
    committed -- no --> discard[Discard the events]
    discard --> done
    enqueue --> done
```

Stored events that were not reserved stay in the database and are picked up by the unclaimed check, see [durability-flow.md](durability-flow.md).

## Publishing without an entity (`EventPublisher.PublishAsync`)

```mermaid
flowchart TD
    start([PublishAsync called]) --> create["Create one queued event per subscription<br/>of the event"]
    create --> durable{"Any durable<br/>subscription?"}
    durable -- no --> enqueue["Put the reserved and the not-durable events<br/>in the queue of their subscription"]
    durable -- yes --> claim["Reserve for this host as many events<br/>as each subscription queue has room for"]
    claim --> save[Store the durable events in a save of their own]
    save --> saved{Saved?}
    saved -- no --> fail([Throw, nothing is handed over])
    saved -- yes --> enqueue
    enqueue --> done([End])
```
