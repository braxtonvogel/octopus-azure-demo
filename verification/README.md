# Verification techniques

One worked example of each technique from the talk "Turning slop into gold" (Cursor/Graphbot, 9:40 to 13:16), each runnable as an automated check.
The idea: an AI agent can change the code, run these, and know whether it broke the software.

| Technique | What it checks here | Where | Run it | Status |
|---|---|---|---|---|
| Property-based testing | For generated inputs: paging shows every note exactly once, newest first, including at page boundaries and with equal timestamps; a note is saved exactly when valid and shown as its own escaped text; any `?p=` value shows exactly the clamped page | `DemoApp.Tests/PropertyTests.cs` (FsCheck) | `dotnet test DemoApp.Tests/DemoApp.Tests.csproj` | Passing. Checked by hand while writing them: an off-by-one in "Older", dropping the Id tie-break, and a wrong lower clamp each make a property fail. The upper clamp (page 1000) is not exercised by these tests (it needs a database with over a thousand pages). Lean shows the offset fits in an int if the clamp holds, and `check.sh` confirms the constants match the C#; nothing checks that the clamp is applied |
| Runtime verification | The app's pages in a real browser, against a real port: add, order, paging, markup shown as text, blank note rejected by the server, length limit, counter off | `verification/runtime/` (`FEATURE-MAP.md`, `driver.cjs`, `verify.cjs`, `RuntimeHost`) | `verification/runtime/run.sh` | Passing in CI. Checked by hand: it fails when the page emits raw markup. Leaves screenshots and a video in `artifacts/` |
| State chart | The life of a note (outbox, queue, worker, dead letter), and a check that the chart and the model name the same actions | `verification/STATECHART.md`, `check-statechart.py` | `python3 verification/check-statechart.py` | Passing. It compares action names only, not transitions |
| Formal verification (TLA+) | A model of the outbox, Service Bus and worker flow: no saved note is lost, none is stored twice, and every saved note ends stored or dead-lettered | `verification/tla/NoteFlow.tla` and the `.cfg` files | `verification/tla/run.sh` | Passing. The good model checks 529 states (two notes). Three broken variants are each caught, and two probes show the model can dead-letter and store a note |
| Formal verification (Lean) | Paging arithmetic, for all inputs: pages never overlap, every note is on exactly one page, "Older" appears exactly when a note follows, and the offset fits in Int32 | `verification/lean/Paging.lean` | `verification/lean/check.sh` | Passing (6 theorems, none unfinished). The script fails if the C# clamps (page 1..1000, size 1..200) change and the proof is not updated |

All of these run in CI in `.github/workflows/verification.yml` (job `models` for TLA+, Lean and the state chart; job `runtime` for the browser). The property tests run in the existing `test` job.
The TLA+ jar and the Lean release are downloaded by the scripts and checked against a pinned SHA-256 before they run.


## What these do not show
- **TLA+ is a model of the design, not of the C#.** It does not model the real duplicate protection (the primary key on `ProcessedNote`), the real retry policy (three retries, then the error queue, in `WorkerHost.cs`), the saga timeout, or the fallback that saves a note without publishing when Service Bus is not configured. `AtomicOutbox` and `IdempotentHandler` are switches in the model, not facts read from the code: if `OutboxNoteWriter` changed to publish after the commit, the model would not notice. The code-level evidence for that flow is `DemoApp.SystemTests/NoteFlowTests.cs` and the smoke test. `SagaMatchesRows` is only a sanity check, because the model sets both together.
- **Lean proves arithmetic about a hand-written copy** of the paging code (the model at the top of `Paging.lean`). It does not cover ordering, and it uses `Nat`, so Int32 overflow is shown as a bound, not modelled. The script ties the clamp constants to the C#, nothing more.
- **The runtime check runs the app's pages inside a test host** (`WebApplicationFactory` on a real port) with SQLite, a page size of 5 and a write limit of 100. It is not the container image, and it does not touch Azure SQL, Service Bus or the Octopus flag provider. The blank-note and length checks only show the browser and server behave as listed; the property tests cover the server side in depth.
- **CI does not keep the runtime screenshots or video** when a run fails. Run `verification/runtime/run.sh` locally to get them.

Runtime verification needs Chromium and Playwright. `run.sh` expects `playwright` to resolve for node (global install or `NODE_PATH`); CI installs it.
The scripts need Linux, `sha256sum`, `unzip`, Java (TLA+), Python 3 and Node.
