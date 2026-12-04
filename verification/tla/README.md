# NoteFlow (TLA+)

`NoteFlow.tla` models a note's path: app save + outbox (one transaction) -> Service Bus queue (at-least-once) -> worker handler -> saga.
It has two switches, so the design decisions become things the model checker (TLC) can break:

| Config | Switch | Expected result |
|---|---|---|
| `NoteFlow.good.cfg` | atomic outbox, idempotent handler | all invariants and the liveness property hold |
| `NoteFlow.nonatomic.cfg` | save and publish as two steps | `NoLostNote` is violated (the app dies between the steps) |
| `NoteFlow.nonidempotent.cfg` | handler adds a row per delivery | `NoDuplicateRows` is violated (a repeated message) |

Run (needs Java 11+ and `tla2tools.jar` from https://github.com/tlaplus/tlaplus/releases):

```bash
java -cp tla2tools.jar tlc2.TLC -workers 2 -config NoteFlow.good.cfg NoteFlow.tla
```

**Status: written but TLC has not been run on it yet.** Do not treat the three results above as observed until it has.
