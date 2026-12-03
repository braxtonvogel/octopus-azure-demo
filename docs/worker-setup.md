# Notes Worker: setup and status

`DemoApp.Worker` (Wolverine) receives `NoteCreated` events from Azure Service Bus and stores a `ProcessedNote` in its
own database; a saga completes when the note is processed. The Notes App publishes the event through Wolverine's EF
outbox when `ConnectionStrings:ServiceBus` is set (see `DemoApp/Messaging/NoteMessaging.cs`).
Each PR environment `pr-<N>` gets its own copy of everything, next to the Notes App's `pr-<N>` resources.

| Thing | Name per PR env | Made by |
|---|---|---|
| Service Bus namespace (Standard) | `sb-braxtonvogel-pr-<N>` | `octopus/worker-runbook-provision.ps1` |
| Queue | `note-created` (must exist: nothing auto-provisions it) | same |
| SAS rule on the namespace | `wolverine` (Manage, Listen, Send) | same |
| Worker database (free tier) | `notes-worker-pr-<N>`, user `worker_pr` | same |
| Worker Container App (no ingress, scales 0 to 1 on queue length) | `notes-wkr-pr-<N>` | same, then `worker-deploy-step.ps1` |
| Notes App wired to the queue | secret `sb-conn` + env vars on `notes-app-pr-<N>` | `worker-smoke-test.ps1` |
| Cleanup | worker app, worker DB, namespace | `octopus/worker-runbook-deprovision.ps1` |

Flow on a PR that touches the worker or the app's messaging: `worker-pr-env.yml` runs the unit tests, builds
`ghcr.io/braxtonvogel/octopus-azure-demo-worker:1.0.0-pr.<N>.<run>.<attempt>`, and creates a release in the
"PR Environments" channel of the Octopus project "Notes Worker". Octopus runs the provision runbook, the deploy step,
then the smoke test. The smoke test waits for the Notes App's own PR app, wires it to the queue (once), saves a note
through the real page, and waits for that note to appear in the worker's database with its saga completed. That proves
app outbox -> real Service Bus -> KEDA scale-up -> handler -> saga. The Notes App scripts are not changed.
After a merge to main, `worker-build.yml` (system tests against the emulator, then the image build) pushes `1.0.<run>`.

## Cost
Service Bus Standard bills by the hour while the namespace exists (about $10 a month at list price). A PR environment
that lives a day costs well under a dollar, and `worker-runbook-provision.ps1` caps PR workers at 2. The deprovision
runbook deletes the namespace when the PR closes. To try the cheaper Basic tier, change `$sbSku` in the provision script.
Every PR environment that touches the worker also uses 2 of the 10 free-tier databases Azure allows per subscription.

## One-time setup (needs Azure and Octopus access)

1. **Azure**: register the resource provider once: `az provider register --namespace Microsoft.ServiceBus`.
   `octopus-deployer` needs the rights it already has on `rg-octopus-demo` (it must be able to create Service Bus namespaces there).
2. **GHCR**: the first worker image push creates a new *private* package, `octopus-azure-demo-worker`. Make it public
   (as the app's package is), or set `GhcrUsername` and Sensitive `GhcrToken` in the Octopus project; the provision runbook uses them.
3. **Octopus project "Notes Worker"**, modelled on "Notes App":
   - Package reference `worker-image` on the GHCR Docker feed: `braxtonvogel/octopus-azure-demo-worker`.
   - Channel "PR Environments" with the same ephemeral environment template (`pr-#{Octopus.Release.CustomFields[PullRequestNumber]}`) and auto-deploy.
   - Deployment process: step 1 Azure Script `worker-deploy-step.ps1` (with the `worker-image` package reference),
     step 2 Azure Script `worker-smoke-test.ps1`. Both use the `octopus-deployer` Azure account.
   - Runbooks, set as the ephemeral environment provision and deprovision runbooks, published:
     "Provision PR environment" (`worker-runbook-provision.ps1`) and "Deprovision PR environment" (`worker-runbook-deprovision.ps1`).
   - The OIDC service account in `OCTOPUS_SERVICE_ACCOUNT_ID` needs permission on the new project.
   - Paste each script inline into its step; keep the copies in `octopus/` and in Octopus in sync.

## Verified on PR #16 (from the Octopus logs of the first full run)

- Provision runbook, deploy step and smoke test all succeeded on real Azure in about 3 minutes: Service Bus namespace
  (Standard) with queue `note-created`, the worker database and user, the worker Container App with its KEDA rule, and the
  Notes App wired to the queue.
- The smoke test saved a note through the Notes App and the worker stored it with its saga completed, after the worker
  scaled up from zero. So the `az` flags, schema creation on an empty database, the single `wolverine` rule (Manage,
  Listen, Send) and the Standard tier all work, and the worker image builds in CI.
- The Octopus log shows a few lines marked "Error" that only say "Running ..". That is `az`'s progress output, not a failure.

## Still not verified

- **Cleanup**: the deprovision runbook and `deprovision-ephemeral-environment` for "Notes Worker" have not run. That includes
  how it behaves when the Notes App has already deprovisioned the shared `pr-<N>` environment (or the reverse). After a PR
  closes, check that `sb-braxtonvogel-pr-<N>`, `notes-wkr-pr-<N>` and `notes-worker-pr-<N>` are gone, because the namespace bills hourly.
- **Narrower Service Bus rights** than Manage, Listen and Send, and the cheaper **Basic** tier, are untested.
- That the Notes App's queue wiring survives a later Notes App deploy (the deploy script merges env vars, so it should).
- The worker is only wired for PR environments. Dev, Staging and Production have no worker yet.
