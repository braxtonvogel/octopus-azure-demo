# Notes Worker: setup and status

The worker receives messages from an Azure Service Bus queue and stores each one in its own database.
Each PR environment `pr-<N>` gets its own copy of everything, next to the Notes App's `pr-<N>` resources.

| Thing | Name per PR env | Made by |
|---|---|---|
| Service Bus namespace (Basic) | `sb-braxtonvogel-pr-<N>` | `octopus/worker-runbook-provision.ps1` |
| Queue | `notes-events` (5 deliveries, then dead-letter) | same |
| SAS rules on the queue | `worker-listen`, `scaler-manage`, `smoke-send` | same |
| Worker database (free tier) | `notes-worker-pr-<N>`, user `worker_pr` | same |
| Container App (no ingress, scales 0 to 1) | `notes-wkr-pr-<N>` | same, then `worker-deploy-step.ps1` |
| Cleanup | all of the above | `octopus/worker-runbook-deprovision.ps1` |

Flow on a PR that touches the worker: `worker-pr-env.yml` runs the tests, builds
`ghcr.io/braxtonvogel/octopus-azure-demo-worker:1.0.0-pr.<N>.<run>.<attempt>`, and creates a release in the
"PR Environments" channel of the Octopus project "Notes Worker". Octopus runs the provision runbook, the deploy step,
then the smoke test, which sends a real message to the queue and waits for the worker to store it.

## One-time setup (needs Azure and Octopus access)

1. **Azure**: register the resource provider once: `az provider register --namespace Microsoft.ServiceBus`.
   `octopus-deployer` needs the same rights it already has on `rg-octopus-demo` (it must be able to create Service Bus
   namespaces there).
2. **GHCR**: the first worker image push creates a new *private* package, `octopus-azure-demo-worker`. Make it public
   (as the app's package is), or set `GhcrUsername` and Sensitive `GhcrToken` in the Octopus project; the provision
   runbook already uses them.
3. **Octopus project "Notes Worker"**, modelled on "Notes App":
   - Package reference `worker-image` on the GHCR Docker feed: `braxtonvogel/octopus-azure-demo-worker`.
   - Channel "PR Environments" with the same ephemeral environment template (`pr-#{Octopus.Release.CustomFields[PullRequestNumber]}`) and auto-deploy.
   - Deployment process: step 1 Azure Script `worker-deploy-step.ps1` (with the `worker-image` package reference),
     step 2 Azure Script `worker-smoke-test.ps1`. Both use the `octopus-deployer` Azure account.
   - Runbooks, set as the ephemeral environment provision and deprovision runbooks: "Provision PR environment"
     (`worker-runbook-provision.ps1`) and "Deprovision PR environment" (`worker-runbook-deprovision.ps1`).
   - The OIDC service account in `OCTOPUS_SERVICE_ACCOUNT_ID` needs permission on the new project.
   - Paste each script inline into its step; keep the copies in `octopus/` and in Octopus in sync.

## Not yet verified (nothing here has run against real Azure or Octopus)

- The scripts parse (PowerShell 7.6) and the SAS token code matches an independent HMAC, but no `az` command has run.
- `az servicebus ... --rights` with several values, and the Container App `--scale-rule-*` flags, are written from the
  CLI docs and unchecked. KEDA's connection-string scaler is assumed to need the Manage right (hence `scaler-manage`).
- Whether `deprovision-ephemeral-environment` for "Notes Worker" behaves when the Notes App has already deprovisioned
  the shared `pr-<N>` environment (or the reverse).
- Whether the worker's first start (scale-up, image pull, resume of a paused serverless DB, `Migrate()`) fits inside the
  smoke test's 8 minute wait.
- The Docker image build (`Dockerfile.worker`): no Docker daemon was available. `dotnet publish` of the worker works.
