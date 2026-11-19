# Simulator accounting — Phase 2, slice 1

The private .NET simulator is the source of synthetic commerce truth, not a real payment processor. These routes are local/Testing-only and are not a production-authorized integration. No reset/fault/evaluator-control API or core refund workflow is added in this slice.

## Read a paid order

`GET /api/v1/tenants/{tenant}/purchases/{reference}` returns `reference`, `revision`, `currency` (`USD`), `deliveredAt` and `lines`. A line contains its stable `reference`, SKU, purchased quantity, actual paid unit cents after discounts, replaced/refunded quantities, cumulative refunded cents, remaining refundable cents and current stock. The response permits at most 100 lines and rejects larger orders instead of silently truncating them.

The original order row remains the authoritative `primary` line. Additional lines are stored in `OrderLines` with tenant-qualified order/inventory relationships. Different lines can share a SKU without sharing paid-unit entitlement; replacement stock is shared by SKU. This layout preserves existing Phase 1 order/proposal/operation identities without resetting or duplicating their balances.

The existing `GET .../orders/{reference}` remains a primary-line projection, now including `refundedQuantity`. The core replacement policy subtracts refunded as well as replaced units. It does not infer a different line from a shared SKU or automatically propose a multi-line remedy.

## Line-specific operations

`POST .../operations/{key}/refund`:

```json
{"orderReference":"<fresh-order>","lineReference":"line-2","quantity":1,"amountCents":1200,"expectedRevision":1}
```

`POST .../operations/{key}/replacement`:

```json
{"orderReference":"<fresh-order>","lineReference":"primary","quantity":1,"expectedRevision":2}
```

A successful new operation returns 201 and a Location. The operation response includes ID/key, order/line, SKU, quantity, kind, integer-cent value and source status. Refunds are immediately confirmed as `refunded` in this source model; replacements start `created`, then become `dispatched` through the existing source dispatch command. Dispatching a refund returns 409. `GET .../operations/{key}` returns either kind by original key.

Identical key/payload replay returns 200 with its original identity and status, before checking current revision or remaining units. Changing amount, quantity, order, line, revision or kind under an existing key returns 409. The key namespace is shared across operation kinds and scoped to a tenant. Phase 1's original `POST .../operations/{key}` retains its payload/hash format and price/delivery preconditions, including for operations persisted before the upgrade.

## Economic rules

- Quantities and prices are positive integers; refund amounts use positive 64-bit integer cents. Currency is USD. Tax, shipping, FX and fractional-cent allocation are excluded.
- Each refund settles its explicitly selected number of unremedied units once. Its amount can be less than, but cannot exceed, the paid value of those units. Partial refunds therefore do not grant a later replacement or a second top-up on those settled units.
- `refundedQuantity + replacedQuantity <= purchasedQuantity` for every line. Remaining refundable cents is the paid value of still-unremedied units, not the difference between total paid and cash refunded on already-settled units.
- Refunds never replenish stock. Replacements consume both stock and paid-unit entitlement. New line commands require a positive expected order revision; a stale revision returns 409. Each accepted remedy increments it once; replay/rejection/dispatch does not.
- Serialize operation key → order → inventory (for replacement). Balances, stock, revision and operation identity commit in one transaction. A failed precondition leaves no business mutation or successful-operation record. Database constraints additionally reject impossible cumulative balances, including overflow-sensitive quantity sums.

`400` is an invalid contract; `404` is a missing tenant-qualified order/line/key; `409` is a changed source, exhausted entitlement, insufficient stock, excess refund, changed key payload or invalid operation kind. Problem responses contain a machine-readable `code`. Rejection records/events and deterministic faults are not implemented here.

## Verification

```bash
docker compose run --rm --no-deps tools dotnet test ResolveOps.slnx --no-restore --filter 'FullyQualifiedName~RefundAccountingTests|FullyQualifiedName~PaidLine'
docker compose run --rm --no-deps tools
```

The source test fixtures insert fresh synthetic order/SKU identities in the guarded test databases. Tests verify separate line balances, shared-SKU stock, refund/replacement races through both old and new routes, same/different keys, stale revisions, paid-value limits, restart replay, malformed contracts, direct SQL constraints and migration from the pre-Phase-2 schema with an existing operation. Fresh test-only schemas are preserved, not dropped. Do not reset volumes or modify fixed demo orders to reproduce these checks.

The four-slice scope and deferred controls/oracle/catalog are in [Phase 2 slices](phase-2-slices.md). Core refund proposals/approvals/recovery, real sessions/RLS, agents and distributed exactly-once guarantees are not claimed by source accounting tests.
