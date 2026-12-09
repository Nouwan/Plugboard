# Channel flow: a subscription worker handling an event

Every subscription has its own queue and its own workers. Attempts are counted when the event is reserved, not here.

```mermaid
flowchart TD
    start([Worker takes an event from the queue of its subscription]) --> isDurable{"Subscription<br/>durable?"}

    isDurable -- no --> runOnce["Run handler in a DI scope,<br/>cancel after MaxDuration"]
    runOnce --> onceOk{"Handler<br/>succeeded?"}
    onceOk -- no --> drop[Log a warning, the event is dropped]
    onceOk -- yes --> done([End])
    drop --> done

    isDurable -- yes --> past{"Attempts ><br/>MaxAttempts?"}
    past -- yes --> dead[Move event to dead letters]
    past -- no --> run["Run handler in a DI scope,<br/>cancel after MaxDuration"]
    run --> ok{"Handler<br/>succeeded?"}
    ok -- yes --> finish[Delete event from the event queue]
    ok -- no --> last{"Attempts >=<br/>MaxAttempts?"}
    last -- yes --> dead
    last -- no --> retry["Keep it reserved for this host,<br/>postponed until now + backoff"]
    dead --> done
    finish --> done
    retry --> done
```

Deleting and retrying only touch the row when its id, owner and attempts are unchanged; when another host took the event over, nothing is written. A postponed event that is due is picked up by the postponed check, see [durability-flow.md](durability-flow.md).
