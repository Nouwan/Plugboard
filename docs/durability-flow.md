# Durability flow: postponed, stale and unclaimed events

Three checks find events of durable subscriptions that are not in a queue and hand each one to the same claim handler.

| Check | Finds events that |
|---|---|
| Postponed | this host holds and whose postponed time has passed |
| Stale | this host holds, are not postponed, and were not touched for `StaleEventTimeout` |
| Unclaimed | nobody holds, are not postponed or whose postponed time has passed, and belong to a durable subscription on this host |

A postponed event carries a time (`NotBefore`) before which it is not handled. Retries after a failed attempt use this.

## A check

```mermaid
flowchart TD
    start([Check timer elapsed]) --> publish["Publish its check event<br/>(PostponedCheckDue, StaleCheckDue or UnclaimedCheckDue)"]
    publish --> read[Read the 10 oldest events the check looks for]
    read --> left{"Event<br/>left?"}
    left -- no --> done([End])
    left -- yes --> found[Publish ClaimableEventFound for that event]
    found --> left
```

## Claiming one event

```mermaid
flowchart TD
    start([ClaimableEventFound received]) --> room{"Queue of its subscription has room<br/>and does not hold the event already?"}
    room -- no --> done([End])
    room -- yes --> reserve["Reserve the event for this host, Attempts + 1<br/>(only if owner and attempts are unchanged)"]
    reserve --> reserved{Reserved?}
    reserved -- no --> done
    reserved -- yes --> enqueue[Put the event in the queue of its subscription]
    enqueue --> done
```

An event that is skipped is found again on the next tick of its check.
