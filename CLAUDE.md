# CLAUDE.md: octopus-azure-demo
Notes app (ASP.NET Razor Pages + EF Core) used to learn Octopus Deploy multi-environment releases on Azure.
GitHub Actions builds the image; Octopus deploys it to Azure Container Apps (Dev, Staging, Prod, and per-PR envs).

## Stack
.NET 11 (global.json), ASP.NET Razor Pages, EF Core 11 SqlServer, Docker, GHCR, GitHub Actions,
Octopus Deploy, Azure Container Apps, Azure SQL. The container listens on 8080.

## Commands
- Build: `dotnet build DemoApp`
- Run locally: `dotnet run --project DemoApp`
- New migration: `dotnet ef migrations add <Name> --project DemoApp`
- Image: `docker build .`
- Workflow lint: `actionlint .github/workflows/*.yml`
- Test: `dotnet test DemoApp.Tests/DemoApp.Tests.csproj` (includes the property tests)
- Verification checks (run these after a change to `DemoApp/` or `verification/`; details in `verification/README.md`): `verification/runtime/run.sh` (real browser), `verification/tla/run.sh` (TLA+), `verification/lean/check.sh` (Lean), `python3 verification/check-statechart.py`

## Folder map
- `DemoApp/`: the app. `Program.cs` (startup, runs `Database.Migrate()`), `Data/` (DbContext), `Pages/`, `Migrations/`.
- `DemoApp.Tests/`: xunit tests (WebApplicationFactory + EF Sqlite) for rate limiting, note input limits and paging; excluded from the image by `.dockerignore`.
- `Dockerfile`: multi-stage build of DemoApp.
- `.github/workflows/worker-pr-env.yml`: PRs that touch the worker or `DemoApp/Messaging` -> worker image `:1.0.0-pr.<N>.<run>.<attempt>` + release in Octopus project "Notes Worker"; cleanup on close. Setup, cost and what is not yet verified: `docs/worker-setup.md`.
- `.github/workflows/build.yml`: push to main -> `ghcr.io/braxtonvogel/octopus-azure-demo:1.0.<run>`.
- `.github/workflows/pr-env.yml`: same-repo PRs -> `:1.0.0-pr.<N>.<run>.<attempt>` + Octopus release; cleanup on close.
- `verification/`: the verification techniques (property tests live in `DemoApp.Tests/PropertyTests.cs`): `runtime/` (real-browser check, feature map, driver CLI), `tla/` (TLA+ model of the note flow), `lean/` (paging proofs), `STATECHART.md`. Overview and how to run each: `verification/README.md`. CI: `.github/workflows/verification.yml`.
- `docs/daily-runbook.md`: the daily run book (morning checklist + what the automated Octopus runbook "Daily health check" does).
- `octopus/`: Octopus scripts (`deploy-step.ps1`, PR env provision/deprovision runbooks, `runbook-provision-tenant.ps1`, `runbook-daily-health-check.ps1`). New databases are created with 1 max vCore because the subscription's vCore quota is 10 in total (it blocked a PR environment once). Production also has tenants (Tenant A, Tenant B): each has its own Container App `notes-app-<TenantSlug>` and free-tier DB `notes-<TenantSlug>`; `TenantSlug` is a per-tenant project template variable and must be unique per tenant.

## Conventions
- Build and release are separate: Actions builds and pushes images; Octopus creates releases and deploys.
- Deploys never use `latest`; versions are pinned (see the version check in `octopus/deploy-step.ps1`).
- Secrets only via Octopus Sensitive variables and Container Apps `secretref:`. Never in code, logs, or PR text.
- Migrations are committed with the model change that needs them.
- Feature flags are Octopus Feature Flags read through OpenFeature (`Program.cs`). `deploy-step.ps1` passes Octopus's client identifier to the app as secret `ff-client-id`; real deployments (Dev, Staging, Production, tenants, PR environments) log "Feature flag client identifier set", so Octopus does supply it, but which of the two variable names resolved is not known. The deploy script is also stored inline in the Octopus step, so keep the two copies in sync. Flags default to off. Current flag: `note-character-counter`.

## Definition of done
- On a PR, the `pr-env` workflow is green (`test`, then `deploy` to the PR env). `build.yml` runs only on push to main, not on PRs, so check its `test` and `build` jobs after merge. `actionlint` clean for workflow edits.
- No secrets in code or PR text; no logs or screenshots in PRs.
- Never `--no-verify` or force-push.
- `test` job green; new behavior has tests in `DemoApp.Tests/`. For a change to `DemoApp/` or `verification/`, the `verification` workflow is green too (it is separate from `pr-env`). Say what you couldn't verify.

## Known traps
- `Database.Migrate()` runs at startup: a paused serverless DB can outlast the Container App startup probe.
- `az` is a native command: `$ErrorActionPreference = 'Stop'` doesn't catch it; check `$LASTEXITCODE` after each call.
- Never use `pull_request_target` in workflows.
- `Database.Migrate()` needs DDL rights (db_ddladmin) for the app's DB user.
- Worker PR env: `octopus/worker-*.ps1` (project "Notes Worker") create Service Bus namespace `sb-braxtonvogel-<env>` (queue `note-created`), DB `notes-worker-<env>` and Container App `notes-wkr-<env>` (no ingress, KEDA 0 to 1; `notes-wkr-` keeps the name within ACA's 32 characters). `worker-smoke-test.ps1` wires the Notes App to the queue and saves a real note. Stored inline in the Octopus steps too: keep both copies in sync. A scaled-to-zero worker passes the deploy step's "revision ready" check without running, so only the smoke test proves the image works.
- Rate limiter trusts only the rightmost X-Forwarded-For (one proxy: ACA ingress); revisit `ForwardLimit`/known proxies if Front Door or another proxy is added.

## End-of-run summary
Goal; files changed and why; commands run and results; what couldn't be verified; open questions.
