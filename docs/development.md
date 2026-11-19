# Local development

The core provides cases, append-only messages, version-checked intake commands, cursor-paged audit history, a separate stateful commerce simulator, canonical original-SKU replacement proposals, development approvals, a durable action/attempt ledger, and manual execution/reconciliation. See the [replacement walkthrough](manual-replacement.md) and [interaction APIs](case-interactions.md) for examples. Core refunds, swaps, real authentication, RLS, and automated scheduling are not implemented. Tenant-qualified URLs are data scoping, not authentication. Both APIs refuse to start outside Development/Testing; only the core API has a loopback host port.

Phase 2 slice 1 extends the private simulator with multi-line paid orders, partial refunds and shared refund/replacement entitlement. The core still exposes only the manual original-SKU replacement workflow, not refund proposals/execution. See [simulator accounting](simulator-accounting.md) and the [four-slice plan](phase-2-slices.md). The simulator's additive migration preserves existing data and operation hashes; never reset the volume to upgrade it.

Slice 2 adds [evaluator controls](simulator-controls.md), disabled by default. Fresh isolated scenarios carry persistent fault schedules, a virtual source clock and signed canonical events with controlled delivery. Only the simulator receives evaluator/signing environment keys; keep retained secrets outside the project bind mount, not in the shared workspace. Core/agent processes must not receive evaluator credentials. Source clock advancement does not replace the core system/expiry clock or introduce a background worker/webhook inbox.

## Requirements

- Docker Engine and Docker Compose.
- No system-wide .NET installation is required: Compose uses the verified Microsoft .NET 10 SDK image and global.json pins SDK 10.0.403.
- Commands run from the ResolveOps directory.
- On a machine with different user/group IDs, set RESOLVEOPS_UID and RESOLVEOPS_GID to match before running the SDK container. Defaults are 1000/1000.

## Start

```bash
mkdir -p .cache/dotnet .cache/nuget
docker compose up -d --wait --wait-timeout 180 api
docker compose logs -f api
```

The first start restores packages, applies the checked-in core and simulator migrations, and seeds fictional Northstar data. PostgreSQL and the simulator are private to the Compose network. Data persists in the ResolveOps-specific volume, independently of other applications.

Init SQL runs only for a new volume. This workspace already has `resolveops_sim` and `resolveops_sim_tests`. On another existing installation, inspect database names and create only those exact missing databases through PostgreSQL; do not reset/delete the volume.

```bash
curl http://localhost:18180/health/live
curl http://localhost:18180/health/ready
```

## Create a synthetic case

For the complete case/message → approval → execution/replay → dispatch demonstration, run `docker compose run --rm demo`. To leave an actual approval-required proposal waiting for inspection, use the seed-only command in the [Phase 1 demo runbook](phase-1-demo.md). Each run adds fresh synthetic records without resetting stock or existing cases.

```bash
curl -i http://localhost:18180/api/v1/tenants/11111111-1111-1111-1111-111111111111/cases \
  -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: first-demo-case' \
  -d '{"goal":"Replace the damaged item.","orderReference":"order-demo-104","workflowKind":"damaged_item_replacement"}'
```

The first request returns 201 with a Location header. Repeating the same request/key returns the existing case with 200. Reusing the key for changed content returns 409. Read the case at its returned Location and its audit history at `<Location>/timeline`.

Cases start at status `open`, version `1`. The replacement workflow verifies the source order and changes status through audited use cases; callers cannot set status directly. Unknown JSON fields are rejected rather than bound to persisted entities.

## Test and check formatting

```bash
docker compose run --rm tools
docker compose run --rm tools dotnet format ResolveOps.slnx --verify-no-changes --no-restore
docker compose run --rm tools dotnet build ResolveOps.slnx --no-restore -warnaserror
```

Tests host both real ASP.NET applications and use `resolveops_tests` plus `resolveops_sim_tests`; the schema-readiness test reads `resolveops_empty_tests` with migration-on-startup disabled. They never delete/reset application data. Each mutation scenario inserts a fresh synthetic order/SKU, and policy tests use a fixed clock. Fault handlers wrap the real simulator pipeline, including a transaction that commits before its response is dropped.

If running tests with a host SDK, provide RESOLVEOPS_TEST_CONNECTION for the dedicated `resolveops_tests` database. The test factory rejects other database names. The Compose database has no published host port by default, so the container-based workflow is the supported starting path.

## Migrations

```bash
docker compose run --rm tools dotnet tool restore
docker compose run --rm tools dotnet ef migrations list --project src/dotnet/ResolveOps.Api
docker compose run --rm tools dotnet ef migrations list --project src/dotnet/ResolveOps.Simulator
```

The tools service supplies Development environment and both database connections for migration tooling. Runtime migration-on-startup is a local convenience. A production release requires separate migration credentials/job and authentication before its environment guard can be changed.

## Stop

```bash
docker compose stop
```

This preserves data. Do not run destructive volume-reset commands against another project's Compose configuration.

## Current operational limits

- The database account and password in Compose are for synthetic local development only; no database port is public.
- Runtime uses the database owner until restricted roles/RLS are implemented in P03. Do not claim database-enforced tenant isolation yet.
- The simulator supports multi-line orders and refund/replacement accounting. The core workflow still targets the primary line only; core refunds, swaps, shared core remedy reservations, proposal re-planning, and async workers remain later-phase work.
- The fixed `local-approver` identity is a development shortcut, not authentication; P03 must replace it before hosted deployment.
- The SDK container and package cache are development conveniences, not a production deployment image.
