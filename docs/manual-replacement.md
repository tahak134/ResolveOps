# Manual replacement walkthrough

This is synthetic local development only. Start from [development setup](development.md). The core API is at `127.0.0.1:18180`; the simulator has no published host port. Both refuse environments other than Development/Testing.

## Seed data and policy

Tenant: `11111111-1111-1111-1111-111111111111` (Northstar Goods).

| Order | SKU | Purchased quantity | Unit price (USD cents) | Initial stock |
|---|---|---|---|---|
| order-demo-104 | MUG-BLUE | 1 | 3500 | 10 |
| order-demo-200 | KETTLE | 1 | 12500 | 10 |

These orders are inserted once with delivery two days before first initialization. Restart never refills stock, resets entitlement, or changes delivery time. Each purchased unit can be replaced once. For repeatable runs use the isolated integration-test fixtures, not application-data resets. Demo orders naturally fall outside policy after 30 days.

The local structured policy supports original-SKU replacements only: 30 days after delivery inclusive, automatic up to 10,000 cents total covered value, approval required above that amount. Quantities and amounts are derived/checked in .NET; approval cannot bypass hard eligibility. Currency is USD only. Proposals and their approvals expire after 15 minutes.

## Execute a replacement

1. Create the case with a fresh idempotency key:

```bash
curl -i http://localhost:18180/api/v1/tenants/11111111-1111-1111-1111-111111111111/cases \
  -H 'Content-Type: application/json' -H 'Idempotency-Key: manual-replacement-demo-1' \
  -d '{"goal":"Replace the damaged item","orderReference":"order-demo-104","workflowKind":"damaged_item_replacement"}'
```

Use its returned ID in every `<case-id>` below. Identical key/content replays the original case; changed content with the same key conflicts.

2. Build the canonical proposal. The caller supplies only quantity, not SKU, amount, policy decision, or hash:

```bash
curl -i -X POST 'http://localhost:18180/api/v1/tenants/11111111-1111-1111-1111-111111111111/cases/<case-id>/replacement/propose' \
  -H 'Content-Type: application/json' -d '{"quantity":1}'
```

For a case using the higher-value order-demo-200, the response enters `awaiting_approval`. Approve it before execution:

```bash
curl -i -X POST 'http://localhost:18180/api/v1/tenants/11111111-1111-1111-1111-111111111111/cases/<case-id>/replacement/approve' \
  -H 'Content-Type: application/json' -d '{"approver":"local-approver"}'
```

The fixed identity is explicitly not authentication. An immutable approval binds the persisted proposal hash and expiry. P03 must replace this shortcut with sessions and approver authorization.

3. Execute the stored proposal:

```bash
curl -i -X POST 'http://localhost:18180/api/v1/tenants/11111111-1111-1111-1111-111111111111/cases/<case-id>/replacement/execute'
```

Core commits its intent/attempt before HTTP, then uses `replacement:<persisted-intent-id-without-hyphens>` as the source key. Source stock, cumulative quantity, and operation record commit atomically. Synchronous success returns 200 and action `succeeded`; the case remains `awaiting_external`. A definitive rejection returns 409; executing/unknown returns 202. Inspect `lastErrorCode` on an uncertain or rejected action.

4. Copy the returned operationKey into this private development simulator command, then ask core to check dispatch:

```bash
docker compose exec -T simulator curl -fsS -X POST 'http://localhost:8080/api/v1/tenants/11111111-1111-1111-1111-111111111111/operations/<operation-key>/dispatch'
curl -i -X POST 'http://localhost:18180/api/v1/tenants/11111111-1111-1111-1111-111111111111/cases/<case-id>/replacement/reconcile'
```

Only source-confirmed `dispatched` resolves the case. Reconciliation before dispatch leaves it waiting; repeated reconciliation adds no duplicate dispatch audit event.

## Inspection and recovery

- `GET <case-Location>`: persisted case/status/version.
- `GET <case-Location>/replacement`: canonical proposal, approval if any, action if any.
- `GET <case-Location>/timeline`: ordered audit events.

Lost or ambiguous provider responses become `unknown`, not fabricated failures/successes. Retrying execution checks the original operation key first. Only authoritative not-found plus fresh eligibility/authority permits a write with that same key. An unavailable lookup never authorizes another write. Confirming an already-existing operation remains valid after proposal expiry. A crashed executing attempt can be reclaimed after its 30-second lease, always using its original key. Recovery is explicitly triggered in this slice; no scheduler is running.

A failed eligibility check on a retry is not proof that the earlier request failed: its own late commit may have consumed the quantity. Core rechecks the original key and confirms the matching result or retains `unknown`. Source lookups serialize with in-flight writes on that key; read-only reconciliation can also repair a previously rejected projection when the source proves the actual outcome.

There is one immutable proposal per case: identical quantity replays it; changed quantity returns `proposal_conflict`. Expired/rejected proposals are not edited or refreshed in place. Full re-planning, rejection/cancellation UI, and a shared core reservation ledger remain deferred. The simulator independently enforces remaining quantity and stock across concurrent operations, including separate cases. No distributed exactly-once delivery is claimed, and no real money, email, or commerce integration is involved.
