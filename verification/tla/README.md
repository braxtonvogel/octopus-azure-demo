# NoteFlow (TLA+)

`NoteFlow.tla` models a note's path: app save + outbox (one transaction) -> Service Bus queue (at-least-once) -> worker handler -> saga.
It has two switches, so the design decisions become things the model checker (TLC) can break:

| Config | Switch | Expected result |
|---|---|---|
| `NoteFlow.good.cfg` | atomic outbox, idempotent handler | all invariants and the liveness property hold |
| `NoteFlow.nonatomic.cfg` | save and publish as two steps | `NoLostNote` is violated (the app dies between the steps) |
| `NoteFlow.nonidempotent.cfg` | handler adds a row per delivery | `NoDuplicateRows` is violated (a repeated message) |
| `NoteFlow.unfair.cfg` | the good model with no fairness | `EventuallyResolved` is violated (a worker that never runs) |

Run (needs Java 11+):

```bash
verification/tla/run.sh
```

`./run.sh` downloads `tla2tools.jar` v1.8.0 (SHA-256 pinned in the script), runs all four configs and fails if any result differs from the table.

**Status:** run on 2026-12-04. All four results matched the table. The good model checks 256 distinct states for two notes (`MaxSends` 2, `MaxDeliveries` 2). That is a small model: it shows the design is sound for two notes and two attempts, not for every size.
