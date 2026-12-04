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
| Cleanup | namespace, worker app, worker DB | `octopus/worker-runbook-deprovision.ps1` |

Flow on a PR that touches the worker or the app's messaging: `worker-pr-env.yml` runs the unit tests, builds
`ghcr.io/braxtonvogel/octopus-azure-demo-worker:1.0.0-pr.<N>.<run>.<attempt>`, and creates a release in the
"PR Environments" channel of the Octopus project "Notes Worker". Octopus runs the provision runbook, the deploy step,
then the smoke test. The smoke test waits for the Notes App's own PR app, wires it to the queue (once), saves a note
through the real page, and waits for that note to appear in the worker's database with its saga completed. That proves
app outbox -> real Service Bus -> KEDA scale-up -> handler -> saga. The Notes App scripts are not changed.
After a merge to main, `worker-build.yml` (system tests against the emulator, then the image build) pushes `1.0.<run>`.

## Cost
Service Bus Standard bills by the hour while the namespace exists (about $10 a month at list price). A PR environment
that lives a day costs well under a dollar. `worker-runbook-provision.ps1` stops a third PR worker from being created, but
it counts worker apps (not namespaces) and two PRs provisioning at the same moment can both pass, so treat 2 as a guard rail.
The deprovision runbook is written to delete the namespace first when the PR closes (it has not run for real yet, see below).
A namespace whose cleanup failed keeps billing until someone deletes it. To try the cheaper Basic tier, change `$sbSku` in the provision script.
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

## Verified on PR #16 (from the Octopus task logs of the first full run; those logs are not stored in this repo)

- Provision runbook, deploy step and smoke test all succeeded on real Azure in about 3 minutes: Service Bus namespace
  (Standard) with queue `note-created`, the worker database and user, the worker Container App with its KEDA rule, and the
  Notes App wired to the queue.
- The smoke test saved a note through the Notes App and the worker stored it with its saga completed, after the worker
  scaled up from zero. So the `az` flags, schema creation on an empty database, the single `wolverine` rule (Manage,
  Listen, Send) and the Standard tier all work, and the worker image builds in CI.
- The Octopus log shows a few lines marked "Error" that only say "Running ..". That is `az`'s progress output, not a failure.

## Gaps you should know about
- A green `worker-pr-env` run only means the image was built and the Octopus release was created. It does not wait for the
  Octopus deployment, so a failed provision, deploy or smoke test shows in Octopus, not in the GitHub check. Look at the release in Octopus.
- The cleanup job runs only when the PR's final diff still touches the paths in the workflow's `paths:` filter. If a later push
  removes every worker change, no cleanup runs: look for a leftover `sb-braxtonvogel-pr-<N>` namespace.
- A red worker cleanup can be harmless (for example a PR whose tests failed never got a release, so there is nothing to deprovision), but check Azure either way.
- GitHub's `paths:` filter looks only at the first 300 changed files, so on a very large PR a worker change outside them may not trigger the deploy or the cleanup.
- The smoke test needs the Notes App's own release to become ready within 10 minutes and treats any database error as "not yet", so a real fault shows up as a timeout, not a clear error.
- Nothing alerts on a leaked namespace (the daily health check does not look at Service Bus). With a limited credit, check
  `az servicebus namespace list --resource-group rg-octopus-demo` after closing worker PRs, or set an Azure budget alert.
- One namespace-level key with Manage, Listen and Send rights is copied into the public Notes App's secret. The app only needs Send.
- Wolverine's scheduled retries and the saga timeout live in the worker's database and do not wake a worker that KEDA has scaled to
  zero (KEDA only reacts to queue messages). The smoke test covers the happy path only.

## Still not verified

- **Cleanup**: the deprovision runbook and `deprovision-ephemeral-environment` for "Notes Worker" have not run. That includes
  how it behaves when the Notes App has already deprovisioned the shared `pr-<N>` environment (or the reverse). After a PR
  closes, check that `sb-braxtonvogel-pr-<N>`, `notes-wkr-pr-<N>` and `notes-worker-pr-<N>` are gone, because the namespace bills hourly.
- **Narrower Service Bus rights** than Manage, Listen and Send, and the cheaper **Basic** tier, are untested.
- That the Notes App's queue wiring survives a later Notes App deploy (the deploy script merges env vars, so it should).
- The worker is only wired for PR environments. Dev, Staging and Production have no worker yet.
