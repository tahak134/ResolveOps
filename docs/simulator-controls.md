# Simulator controls — Phase 2 slice 2

Slice 2 is implemented locally and verified as of 1 November 2026: scoped evaluator scenarios, persisted request fault visits, explicit business time and signed/versioned source events. No Phase 2 commit/push is authorized.

Controls are disabled by default. Enabling requires separate evaluator and signing keys of at least 32 UTF-8 bytes. Only the private simulator receives them; do not place them in core/agent requests, committed files or normal commerce responses. The existing Development/Testing startup restriction still applies. This is local evaluator access, not P03 user authentication/RLS.

Each evaluator-created scenario owns a fresh order/inventory namespace and one clock. Its immutable definition contains a seed, initial UTC business time, up to 10 paid lines/1,000 units, dispatch delay, explicit point/occurrence fault rules and optional reversed event delivery. Reusing the same scenario ID and definition is idempotent; changed definitions conflict. There is no destructive reset: use a fresh scenario ID to replay. A canonical SHA-256 checksum covers the versioned definition and seed, excluding isolation ID; source identities are deterministic within that isolation namespace.

Faults cover 429/503 before a mutation, stale inventory before the stock check, rollback after SaveChanges but before commit, and connection abort after a committed response. Preflight visits persist independently of the business transaction so an injected rollback is not retried forever. Before-commit schedules count validated HTTP mutation requests (not guaranteed committed effects); after-commit schedules count new successful creates, never key replays. Explicit request order is part of reproduction; concurrent request arrival is not claimed deterministic.

The clock advances only through version-checked, idempotent evaluator commands. A due replacement becomes dispatched and emits a shipment event. Refunds emit confirmed refund events at the frozen source time. Business-clock advancement never changes the core's system clock, approval expiry or lease clock.

Canonical events and delivery projections are separate: dropping, delaying or duplicating delivery does not change source truth. Duplicate deliveries retain the exact ID/payload/signature. Events have source revision, source sequence, UTC occurred time and an HMAC-SHA256 signature over their exact serialized payload. Reversed delivery changes order, never source state. This slice exposes bounded evaluator-pulled batches, not a webhook publisher/core event inbox. Re-read earlier ranges after clock advancement to observe delayed events; a maximum source sequence is not a delivery acknowledgement.

The independent [runner/oracle and twenty-scenario catalog](scenario-runner.md) complete slices 3 and 4. Applied-fault evidence is available only through protected `GET <scenario-root>/faults`; a selected but unapplied rule cannot satisfy acceptance. No webhook publishing, core event inbox, destructive reset, production identity or distributed exactly-once guarantee is added here.

## Enable only when needed

The simulator Compose environment accepts `RESOLVEOPS_EVALUATOR_ENABLED` (default `false`), `RESOLVEOPS_EVALUATOR_KEY` and `RESOLVEOPS_EVENT_SIGNING_KEY` (both default empty). Generate distinct values locally, for example with `openssl rand -hex 32`, and retain them outside Git **and outside the shared project bind mount** when later verification/restart is needed. Inject through the host environment; do not save them in a project `.env` file readable by other development containers. Do not use the test fixture credentials. The core and demo services do not receive these environment keys.

Enabled controls fail startup for missing/short/reused keys. Disabled controls have no mapped routes (404); enabled routes without the correct `X-Evaluator-Key` return 401. Existing evaluator scenarios need their signing key for further source mutations; missing signing configuration fails conservatively rather than creating unsigned results. Turning off administration does not erase already-created scenarios or reset their fault/clock state. Changing signing keys requires retaining the old key separately to verify old event signatures.

The simulator has no host port. Use its private network or `docker compose exec -T simulator curl ...` and supply `-H "X-Evaluator-Key: $RESOLVEOPS_EVALUATOR_KEY"` for evaluator routes only.

## Evaluator HTTP contract

Root: `/internal/evaluator/v1/tenants/{tenant}/scenarios/{scenario-uuid}`. Every route below requires the evaluator key.

| Method/suffix | Contract |
|---|---|
| `PUT /` | Create an isolated scenario; 201 new, 200 same definition, 409 changed definition; no destructive reset |
| `GET /` | Scenario ID, seed, checksum, business time, clock version and derived order reference |
| `POST /clock` | `Idempotency-Key` plus `{ "expectedVersion": 1, "seconds": 60 }`; durable original-result replay, changed key payload/stale version conflicts |
| `GET /events` | Canonical signed events; `fromSequence` starts at 1, `limit` 1–100; `nextFromSequence`/`hasMore` describe the scanned source range |
| `GET /deliveries` | Delivery projection of the same bounded source range; up to two copies per source event; reversal is within each requested batch |
| `GET /ledger` | Authoritative operation count/refunded-cent total plus a bounded operation page; optional `afterKey`, `limit` 1–100 |
| `GET /faults` | Applied fault rules only; selected-but-unapplied rules cannot satisfy the required-fault gate |

Example definition (use a fresh scenario UUID):

```json
{
  "schemaVersion": 1,
  "seed": 104,
  "businessTime": "2026-10-20T10:00:00Z",
  "dispatchAfterSeconds": 60,
  "reverseEvents": false,
  "lines": [{"reference":"primary","sku":"MUG","quantity":2,"unitPriceCents":3500,"stock":3}],
  "faults": [{"point":"refund.after_commit_before_response","occurrence":1,"effect":"connection_drop"}]
}
```

The primary line is required; line references are unique, shared logical SKUs must agree on initial stock, quantities are 1–100 per line, and up to 32 rules are allowed. Points/occurrences must be unique and use the allowlist below. The canonical checksum normalizes UTC and sorts lines/rules with ordinal comparison; it includes schema version/seed but no isolation UUID or credentials. There is no hidden global random generator. Repeat the same ordered requests/advances against a fresh namespace to reproduce the same schedule; model output and concurrent arrival order are not claimed deterministic.

Clock steps accept 1–2,592,000 seconds (30 days), between initial years 2000 and 2100. Due dispatches are ordered by due time then operation key, stamped at their scheduled business time, and committed atomically with events and the clock command result. A repeated command cannot re-dispatch or advance time twice. Normal legacy orders remain manually dispatched and are not enrolled into scenario clocks.

## Fault allowlist

| Point | Effect |
|---|---|
| `refund.request`, `replacement.request` | `http_429` or `http_503`, before business execution, with `Retry-After: 1` |
| `refund.before_commit`, `replacement.before_commit` | `fail`: source transaction rolls back after SaveChanges, including balances, stock, operation and canonical events |
| `refund.after_commit_before_response`, `replacement.after_commit_before_response` | `connection_drop`: abort the actual HTTP connection after committed truth exists; lookup/replay uses the original key |
| `replacement.stock` | `stale_stock`: an independent source-stock change to zero with an inventory event; no successful replacement effect |
| `refund.updated`, `replacement.updated`, `shipment.updated`, `inventory.updated` | `drop_event`, `duplicate_event`, or `delay_event` with positive `delaySeconds` up to 30 days |

`occurrence` is 1–1000. Invalid point/effect/delay combinations conflict with neither existing data nor schedules: they return 400 before seeding. Schema-invalid mutation requests must not consume request/precommit schedules. Valid requests may still fail source preconditions before a preselected rollback can activate. Request/precommit visits persist separately so a business rollback does not reset a one-shot fault. Successful-create response-fault visits are committed with the operation; connection abort happens afterward. Replays do not allocate a new response occurrence.

Canonical events return `{ "payload": "<exact JSON string>", "signature": "<uppercase hex HMAC-SHA256>" }`. Verify the UTF-8 bytes of that exact string, not a reserialized object. Payload schema 1 includes tenant/scenario/event identities, sequence, source identity/revision, occurred time, type and typed source data. Missing/duplicate/delayed delivery changes neither its signed payload nor the ledger. Re-read earlier source ranges after advancing time; `nextFromSequence` is not a durable acknowledgement of delayed delivery.

## Checks

```bash
docker compose run --rm --no-deps tools dotnet test ResolveOps.slnx --no-restore --filter 'FullyQualifiedName~Simulation'
docker compose run --rm --no-deps tools
```

The commit-boundary regression uses [EF Core's transaction-committed hook](https://learn.microsoft.com/en-us/dotnet/api/microsoft.entityframeworkcore.diagnostics.dbtransactioninterceptor.transactioncommittedasync?view=efcore-10.0) and an independent PostgreSQL connection. It observes what is already durable before request continuation, not just the final API reply. Actual process-kill testing is not claimed by that probe.

Verified: 138 tests, formatting/verify-no-changes and zero-warning build. An isolated live TCP run in test schema `phase2_tcp_73cc72f2` observed curl status 56 after the refund commit, recovered the original refund, dispatched a replacement at virtual time, independently verified an HMAC with container OpenSSL, and observed four canonical versus five delivered events. Its temporary container and ephemeral credentials were discarded; the test schema was preserved. The ordinary application profile keeps evaluator routes disabled. See [implementation status](implementation-status.md) for run IDs and scope limitations.
