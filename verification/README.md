# Verification techniques

One worked example of each technique from the talk "Turning slop into gold" (Cursor/Graphbot, 9:40 to 13:16), each runnable as an automated check.
The idea: an AI agent can change the code, run these, and know whether it broke the software.

| Technique | What it checks here | Where | Run it | Status |
|---|---|---|---|---|
| Property-based testing | Paging shows every note exactly once, newest first; a note is saved exactly when valid and is always escaped; any `?p=` value gives a normal page | `DemoApp.Tests/PropertyTests.cs` (FsCheck) | `dotnet test DemoApp.Tests/DemoApp.Tests.csproj` | Passing. Each property fails when the matching code is broken on purpose (paging offset, trimming) |
| Runtime verification | The real app, in a real browser: add, order, paging, markup shown as text, blank note, length limit, counter off | `verification/runtime/` (`FEATURE-MAP.md`, `driver.cjs`, `verify.cjs`, `RuntimeHost`) | `verification/runtime/run.sh` | Passing. Fails when the page emits raw markup. Leaves screenshots and a video in `artifacts/` |
| State chart | The life of a note (outbox, queue, worker, dead letter), and a check that chart and model list the same actions | `verification/STATECHART.md`, `check-statechart.py` | `python3 verification/check-statechart.py` | Passing. Fails when an action is renamed in only one of them |
| Formal verification (TLA+) | The outbox to Service Bus to worker flow loses no note, stores none twice, and every note ends up stored or dead-lettered | `verification/tla/NoteFlow.tla` and three `.cfg` files | see `verification/tla/README.md` | Written, **not yet run** |
| Formal verification (Lean) | Paging arithmetic: windows are disjoint, cover every note, and the offset fits in an int | not written | | Not started |

Runtime verification needs Chromium and Playwright. `run.sh` expects `playwright` to resolve for node (global install or `NODE_PATH`).
