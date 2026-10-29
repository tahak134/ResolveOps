# Phase 1 seed and acceptance demo

Requirements: Docker Engine and Compose. Run commands from the repository root. No host .NET SDK, Python, hosted model, real customer, payment, or email account is required. Both APIs and this CLI are Development/Testing-only; the CLI deliberately accepts only the paired Compose development databases on `postgres`. Integration tests use the same runner with isolated application hosts and databases.

## One-command complete demonstration

```bash
docker compose run --rm demo
```

Compose starts/waits for the private simulator, database, and loopback API. The command builds/runs the .NET demo and fails with a nonzero exit code if any acceptance assertion fails. Output is a JSON report with the case URL/ID, fresh order reference, proposal/hash, durable intent and external operation identities, final status, stock, replaced quantity, and attempt count.

Each run creates a new synthetic kettle order/SKU with purchased quantity 1, stock 3, price 12,500 USD cents, and delivery two days ago. It never resets/refills earlier records. It then:

1. Creates a case, records a customer-origin message through the local operator, and starts investigation.
2. Builds the canonical proposal through the business API and checks `awaiting_approval` with total 12,500 cents.
3. Proves execution before approval is blocked without an action intent or stock consumption.
4. Records the development approval and verifies its persisted canonical hash.
5. Executes and replays the same durable intent/result; replay must leave attempt count 1.
6. Checks the case remains `awaiting_external` before dispatch.
7. Dispatches the private synthetic source operation, reconciles twice, and verifies `resolved` with one dispatch audit event.
8. Reads the independent source database and core ledger: stock 3 → 2, replaced quantity 1, one completed attempt, matching external identity, and persisted source status `dispatched`.

This is an executable acceptance demonstration, not an LLM evaluation or a production-readiness claim. Do not describe simulated users as real adoption.

## Seed only: leave a proposal waiting for approval

```bash
docker compose run --rm demo dotnet run --project src/dotnet/ResolveOps.Demo --no-launch-profile -- --seed-only
```

This creates an actual case/message/proposal, verifies that execution is blocked, and stops at `awaiting_approval`. The report has null action/external IDs, final stock 3, and attempt count 0. Open its case URL or read `<case-url>/replacement` and `<case-url>/timeline`. Follow the [manual walkthrough](manual-replacement.md) to approve/execute/dispatch it.

The proposal expires after 15 minutes. To obtain another fresh example, rerun the seed command; it creates new records rather than editing or resurrecting the old proposal. A failed/interrupted run may leave partial synthetic fixtures for inspection; rerunning creates another fixture, never destructive cleanup.

## Re-run all checks

```bash
docker compose run --rm tools dotnet test ResolveOps.slnx --verbosity minimal
docker compose run --rm tools dotnet format ResolveOps.slnx --verify-no-changes --no-restore
docker compose run --rm tools dotnet build ResolveOps.slnx --no-restore -warnaserror
docker compose ps
```

Final acceptance tests include source snapshot/amount changes, approval-hash mismatch, integer-cent quantity totals, expired claim recovery both before and after a source commit, persisted attempts, recreated application hosts, repeatable non-resetting demo runs, and in-flight `executing` status. The crash-cut tests deliberately construct the durable state at a transaction boundary; they do not claim to have killed a worker process. Migration tests apply/reapply each complete migration chain in newly created test-only PostgreSQL namespaces and preserve those namespaces as evidence. They never reset/drop an application schema.

The older fixed demo orders remain available separately; this command does not consume them. Authentication/RLS, refunds, multi-line commerce, policy editing, shared core reservations, queue/scheduler, and the Python agent remain later-phase work. Development identities and database-owner credentials are not suitable for hosting.
