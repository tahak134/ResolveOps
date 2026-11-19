# Phase 2 — simulator and oracle

P02 means R02.1–R02.3 in the original implementation plan. Work is local unless a commit/push is explicitly requested. The four original planning documents remain unchanged. No agent, queue, hosted service, real payment or real customer is needed.

| Slice | Deliverable | Exit evidence |
|---|---|---|
| 1 | Multi-line paid orders, partial refunds and shared refund/replacement entitlement | Atomic source operations; integer-cent limits; stable-key replay; source revisions; concurrent refunds and mixed remedies cannot overspend or reuse units; Phase 1 remains green |
| 2 | Deterministic fault schedule, controllable business clock and versioned source events | Seed/checksum reproduces before/after-commit faults, 429/503, stale stock, missing/duplicate/reversed events; evaluator controls restricted to local/test evaluator access |
| 3 | Isolated scenario runner and independent authoritative-state oracle | Seed fixture, drive a manual source workflow/events, inspect actual state; a deliberately incorrect refund fails even when application output says success; expectations unavailable to runtime tools |
| 4 | Twenty development scenarios, repeatable demo and complete P02 acceptance | Both remedies, multi-line/prior-partial cases, ambiguity/no-action outcomes, concurrency and uncertainty; full regression suite and reproducible result report |

Stack ownership: slices 1–2 extend the existing C#/.NET 10, EF Core and PostgreSQL simulator. Slices 3–4 introduce a separate Python runner/oracle (the planned Python 3.12/pytest toolchain) so expected outcomes are checked independently of the business implementation. Python and the agent are not prerequisites for slice 1; agent work remains later in the original roadmap.

## Slice 1 contract

- The simulator owns paid quantities/amounts, stock, refund totals and immutable operation identities. No financial effect is real.
- Existing `orders/{reference}` and replacement commands retain Phase 1 compatibility. The order row retains its original primary paid line; additional lines have stable references in a separate table. `primary` is reserved for the original line, not an inferred SKU match. This avoids copying/migrating existing paid-unit balances into a second authority.
- A multi-line read exposes revision, USD, delivery time and at most 100 lines. New line-specific refund/replacement commands require the expected order revision. Accepted financial/remedy mutations increment it once; idempotent replay does not.
- A refund names a line, affected quantity and positive integer cents no greater than that quantity's paid value. It settles those units once, including a lower-value partial refund; unused compensation on settled units cannot be reclaimed as another remedy. Refunds do not replenish inventory. Tax/shipping/FX and partial-cent allocation remain excluded. Unit price is the actual discounted paid price.
- Refund and replacement quantities share one entitlement: `refunded + replaced <= purchased`. Remaining refundable value is the paid value of unremedied units, not an invitation to refund units already replaced or settled.
- A tenant/key identifies one operation across both command kinds and all orders/lines. Identical replay returns the original identity, including after restart or a source revision change. Changed payload/kind conflicts.
- Lock operation key, then order, then inventory for a replacement. Commit balances, revision, stock and operation identity together. A rejection has no business effect or successful-operation record. Dispatch applies only to replacements.
- Real authentication/RLS is P03. This slice adds no reset/fault/evaluator-admin route. Core refund proposals/execution are not claimed: the source ledger is exercised manually in simulator integration tests; the existing core replacement path must respect settled units.

## Tracking

Use this Markdown checklist rather than creating external issues or branches. **All four slices are complete and verified as of 19 November 2026.** The user explicitly authorized committing/pushing completed P02 to `main`. See [final acceptance](phase-2-completion.md) and the [twenty-case result summary](results/phase-2-development.json).

Slices 3–4 deliver the isolated Python runner/oracle, applied-fault gates, strict reply/clock/event/stock checks, retained failure/unknown reports, independent acceptable alternatives/prohibitions, scripted ambiguity/no-action decisions and concurrent source races. Final gates passed: 139 .NET tests, 35 Python tests, lint/format/type/build checks, 20/20 catalog cases, wrong-refund negative control and the original Phase 1 CLI. This completes the simulator/oracle phase, not core refunds, an agent or production authentication.

Slice 1 evidence: 105 passing tests, formatting and verify-no-changes, zero-warning warnings-as-errors build, separate Standards/Spec review and live two-line source smoke checks. Review exposed a same-SKU wrong-line recovery bug; its regression failed before explicit primary-line/replacement-kind validation was added, then passed. Migration tests preserve old paid balances, operation IDs and Phase 1 request hashes. See [implementation status](implementation-status.md) for concrete results and [simulator accounting](simulator-accounting.md) for API/settlement rules. This closes the scoped accounting slice, not the whole of P02 or a production/core refund release.

Slice 2 evidence: 138 passing tests, clean formatting/verify/build, review-driven regressions for malformed-request schedule consumption and commit-boundary response decisions, plus an isolated real-HTTP smoke with a post-commit connection reset, successful original-key recovery, virtual dispatch, signature verification and delayed/duplicate/reversed delivery. Controls are disabled by default, key protected and local/Testing only. No data reset or normal-source enrollment into virtual clocks occurs. See [simulator controls](simulator-controls.md) and the detailed [status record](implementation-status.md). P02 still requires the independent oracle and catalog.
