# Plugboard.Events: open items

State: build clean, no tests (see 1).
Paths are relative to `src/Plugboard.Events/`.

## Decided

- **Dead-lettering stays a tracked `SaveChanges`** into the separate `DeadLetters` table: one round trip, atomic, guarded by the concurrency tokens on `QueuedEvent`. The tokens and the `bool` from `SaveChangesRetryAsync` stay for this path.

## A. Tests and docs

1. **No tests.** All were removed for the one-queue-per-subscription redesign; they are rewritten once the design is locked. Nothing has run end to end.
2. **No tests for the retry extensions.** Nothing covers the backoff table or the `false` on a concurrency conflict.
3. **`TransactionScope` and two contexts sharing one transaction are untested.**
4. **No docs/README for events.** Should cover at-least-once, events without subscriptions store nothing, user transactions with `EnableRetryOnFailure`.
5. **No docs on the public surface of subscriptions**: `NotDurable()`, `WithWorkers()`, `EventPublisher`, `[assembly: PublicEventRegistration]`. Belongs with 4.

## B. Behaviour

6. **A row can be claimed by this node and not be in the queue of its subscription**, and is then only recovered by the stale check after `StaleEventTimeout` (1 hour). Two ways in:
    - `FreeRoom` is read before the save; if the queue filled up meanwhile, `Subscription.Enqueue` drops the event.
    - `ReserveAsync` commits, the response is lost, the retry sees 0 rows and the claim handler skips the row.
7. **Events locked by a node whose row is gone are never freed.** The dead host check only sees nodes that still have a row.
8. **Each check takes one batch of 10 per tick** (`Claim.BatchSize`), so a backlog drains at 10 events per interval per check.
9. **A not-durable event is dropped without a log when the queue of its subscription is full** (`Subscription.Enqueue`).
10. **A handler that ignores its cancellation token blocks its worker past `MaxDuration`.**
11. **Retries are silent.** By choice there is no log, so a database outage while writing outcomes shows nothing until it recovers.
12. **`build/` targets are not transitive.**

## C. Rough edges in the code

### Subscription (`Subscriptions/Subscription.cs`)

13. **The `bool` in `_inProgress` is never read**; a set of ids is enough.
14. **Two long inline messages** make `RunDurableAsync` hard to scan.
15. **The context is created before the handler runs** and lives for the whole handler, though it is only used to write the outcome.
16. **Results of `FinishAsync`, `RetryAsync`, `DeadLetterAsync` are dropped.** Intended, but nothing in the code says so.

### Channel (`EventQueue/EventChannel.cs`)

17. **`EnqueueClaimed` filters on `LockedBy`.** Knowing which events were claimed is the caller's job, not the channel's.

### Durability (`Durability/`)

18. **`DurabilityService.StopAsync` keeps a catch-all** that also turns a cancelled shutdown into the "could not be released" warning.
19. **"Postponed" in `PostponedCheck.cs`** is the word we agreed is wrong; these are retries that are due.

### Publish path

20. **`EventOutbox.Commit` calls `Rollback` to clear its state** (`Events/EventOutbox.cs`). It works, but reads as if a commit rolls back.
21. **`time.GetUtcNow()` is read per envelope and again for claiming** (`DbContext/PublishingContextInterceptor.cs`), so one save stamps slightly different times.
22. **`GetOutboxes` runs on every save** and walks the change tracker; cost not measured.

### Store (`DbContext/`)

23. **`Retry.cs` has the retry loop three times** (save, delete, update). That was the price of no delegates; confirm or pick one loop.
24. **`RetryDeadLetterAsync` bypasses the conventions used elsewhere**: plain `SaveChangesAsync`, and `QueuedEvent.RetryDeadLetter` uses `DateTimeOffset.UtcNow` instead of `TimeProvider`.

### Across the library

25. **`ct`, `cancellationToken` and `stoppingToken` are mixed.**
26. **The comment in `build/Plugboard.Events.targets` still says `ISubscriptionBuilder.On(...)`**; the call is `SubscriptionsBuilder.Subscribe(...)`.
