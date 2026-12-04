# Verification techniques

One worked example of each technique from the talk "Turning slop into gold" (Cursor/Graphbot, 9:40 to 13:16), each runnable as an automated check.
The idea: an AI agent can change the code, run these, and know whether it broke the software.

| Technique | What it checks here | Where | Run it | Status |
|---|---|---|---|---|
| Property-based testing | Paging shows every note exactly once, newest first; a note is saved exactly when valid and is always escaped; any `?p=` value gives a normal page | `DemoApp.Tests/PropertyTests.cs` (FsCheck) | `dotnet test DemoApp.Tests/DemoApp.Tests.csproj` | Passing. Each property fails when the matching code is broken on purpose (paging offset, trimming) |
| Runtime verification | The real app, in a real browser: add, order, paging, markup shown as text, blank note, length limit, counter off | `verification/runtime/` (`FEATURE-MAP.md`, `driver.cjs`, `verify.cjs`, `RuntimeHost`) | `verification/runtime/run.sh` | Passing. Fails when the page emits raw markup. Leaves screenshots and a video in `artifacts/` |
| State chart | The life of a note (outbox, queue, worker, dead letter), and a check that chart and model list the same actions | `verification/STATECHART.md`, `check-statechart.py` | `python3 verification/check-statechart.py` | Passing. Fails when an action is renamed in only one of them |
| Formal verification (TLA+) | The outbox to Service Bus to worker flow loses no note, stores none twice, and every note ends up stored or dead-lettered | `verification/tla/NoteFlow.tla` and four `.cfg` files | `verification/tla/run.sh` | Passing for the good model (256 states, two notes). The three broken variants are each caught: lost note, duplicate row, and no progress without fairness |
| Formal verification (Lean) | Paging arithmetic, for all inputs: pages never overlap, every note is on exactly one page, "Older" appears exactly when a note follows, and the offset fits in Int32 | `verification/lean/Paging.lean` | `verification/lean/check.sh` | Passing (5 theorems, no unfinished proofs). Raising the page clamp until it can overflow makes it fail |

Runtime verification needs Chromium and Playwright. `run.sh` expects `playwright` to resolve for node (global install or `NODE_PATH`).

All of these run in CI in `.github/workflows/verification.yml` (job `models` for TLA+, Lean and the state chart; job `runtime` for the browser).
The TLA+ jar and the Lean release are downloaded by the scripts and checked against a pinned SHA-256 before they run.

## What these do not show
- The TLA+ model is small (two notes, two sends, two delivery attempts) and is a model of the design, not of the C# code. It shows the design is sound at that size.
- The Lean proof is about the paging arithmetic as written in the model at the top of `Paging.lean`, not about the C# itself. The property tests and the runtime run cover the C#.
- The runtime check uses SQLite and the real pages. It does not touch Azure SQL, Service Bus or the Octopus flag provider.
