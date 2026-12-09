# Host flow: start, heartbeat, dead hosts, stop

## Host starting

```mermaid
flowchart TD
    start([Host starting]) --> node[Write the node row of this host]
    node --> workers[Start the workers of every subscription]
    workers --> timers["Start the five timers: heartbeat, dead host check,<br/>postponed check, stale check, unclaimed check"]
    timers --> done([End])
```

A timer only publishes a not-durable event; a subscription with one worker does the work.

## Heartbeat

```mermaid
flowchart TD
    start([Heartbeat timer elapsed]) --> publish[Publish HeartbeatDue]
    publish --> update[Set LastSeen on the node row of this host]
    update --> exists{"Row<br/>updated?"}
    exists -- yes --> done([End])
    exists -- no --> insert[Insert the node row]
    insert --> done
```

## Dead hosts

```mermaid
flowchart TD
    start([Dead host check timer elapsed]) --> publish[Publish DeadHostCheckDue]
    publish --> read["Read the hosts without a heartbeat<br/>for NodeTimeout (6 x HeartbeatInterval)"]
    read --> left{"Dead host<br/>left?"}
    left -- no --> done([End])
    left -- yes --> found[Publish DeadHostFound for that host]
    found --> release[Release the events that host holds]
    release --> remove[Remove the node row of that host]
    remove --> left
```

Released events belong to nobody and are picked up by the unclaimed check of any host, see [durability-flow.md](durability-flow.md).

## Host stopping

```mermaid
flowchart TD
    start([Host stopping]) --> stop[Stop the workers and the timers]
    stop --> release[Release the events this host holds]
    release --> remove[Remove the node row of this host]
    remove --> ok{Succeeded?}
    ok -- yes --> done([End])
    ok -- no --> warn["Log a warning; other hosts take the events over<br/>after NodeTimeout"]
    warn --> done
```
