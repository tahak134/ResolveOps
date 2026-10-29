# Phase 1 completion record

**P01 is complete locally as of 29 October 2026.** The requested interaction slice and final acceptance slice are finished. Phase 1 means P01 / R01.1–R01.4 in the original [implementation plan](implementation-plan.md), not the larger Release A or portfolio v1. The original four planning documents remain unchanged.

## Completed interaction slice: case interaction and safe intake

- Persist append-only case messages with local actor, origin, idempotent source identity, and an atomic audit event.
- Support version-checked, idempotent intake commands: start investigation, request information, resume investigation, and escalate before a proposal exists.
- Keep all mutations serialized with the replacement workflow on the same case row. Reject stale versions and invalid transitions; never allow caller-set resolution or new intake commands to bypass an existing proposal/action.
- Add cursor-based access to messages and timeline so bounded responses do not silently hide later history. Preserve the existing timeline array response.
- Verify persistence/replay across application restart, concurrent writes, tenant scoping, malformed input, paging, and integration with the existing manual replacement path.

## Completed final slice: P01 acceptance and handoff

1. Supply an explicit, reproducible development seed/demo that produces an **approval-required proposal**, not merely the existing higher-value source order. Never reset consumed stock, entitlement, or existing application records.
2. Close remaining acceptance-test gaps: source revision/amount conflicts, approval/hash binding, persisted attempts/results and crash/lease recovery, and migration/restart behavior. Fix any failures within this slice.
3. Provide one repeatable command/runbook demonstrating case + message, policy/proposal, approval, durable execution, provider replay, and dispatch-only case resolution without an LLM.
4. Run full formatting, warnings-as-errors build, PostgreSQL tests, independent standards/spec review, and live Docker acceptance. Record actual results against every R01 work package.
5. Mark P01 complete only when every criterion below is evidenced. Do not create another P01 feature slice after this final acceptance slice.

## Completion criteria mapped to the original plan

| Work package | Evidence required |
|---|---|
| R01.1 | Checked-in migrations for cases/messages/proposals/intents/attempts/audit/tenant; bounded create/read/history; explicit versions and transitions; restart persistence |
| R01.2 | Separate application/database; delivered order/SKU/stock; read/create/lookup; stable-key replay; one stock decrement |
| R01.3 | .NET policy + canonical proposal; durable ledger; explicit manual trigger; seeded approval-required proposal; confirmed dispatch completes case; invalid quantities/duplicates rejected safely |
| R01.4 | xUnit eligibility/arithmetic plus real PostgreSQL HTTP/persistence tests; stock/source/amount/quantity conflicts; duplicate keys; persisted external result; final source-state assertions |

Refunds/multi-line commerce/oracle expansion (P02), production sessions/RLS (P03), policy publication, the full proposal revision lifecycle, shared core remedy reservations, queues/scheduler, and the Python agent are **not P01 exit requirements**. They must not be used to extend this deadline. Local approval is not real authorization; the Development/Testing environment guards remain in place.

The user authorized a local commit only for this handoff. Do not push or create another branch without a new explicit request.

## Evidence after the interaction slice

The interaction implementation passes all 61 tests before and after formatting, with no actionable findings from separate Standards/Spec reviews. Formatting, warnings-as-errors build, and live Docker handoff also passed. Evidence is recorded in [implementation status](implementation-status.md).

| P01 area | Current evidence | Final-slice work |
|---|---|---|
| R01.1 | All listed persistence models/migrations now exist; messages, audit, explicit intake versions/transitions, paging and restart/replay tested | Run the final combined acceptance scenario and migration/restart audit |
| R01.2 | Separate simulator/database, atomic stock and operation identity; replay/concurrency tested | Reconfirm as part of the repeatable demo |
| R01.3 | Manual creation, approval, durable execution, unknown recovery and verified dispatch tested | Explicitly seed an approval-required proposal and demonstrate it reproducibly |
| R01.4 | 61 unit/integration tests with real source-state assertions | Close the named acceptance gaps and run all final gates |

## Final acceptance evidence

| Work package | Completed evidence |
|---|---|
| R01.1 | Core migrations, append-only messages, version-checked intake, cursor paging, bounded reads and persisted replay; recreated-host tests retain case/ledger/source state |
| R01.2 | Separate simulator/database, order/SKU/stock and durable operations; public read/create/lookup/dispatch, stable-key replay and concurrent tests; live demo stock 3 → 2 with one replacement |
| R01.3 | Canonical .NET policy/proposal, manual approval/execution, durable attempts and recovery; executable approval-required seed; execution blocked before approval; repeated execution retains one result; only verified dispatch resolves the case |
| R01.4 | 74 passing unit/integration tests, real PostgreSQL final-state assertions, changed source/amount, approval-hash binding, integer-cent quantity totals, lease-expiry recovery on both sides of source commit, migration chains in fresh test-only namespaces and in-flight executing status |

Formatting and verify-no-changes passed. The warnings-as-errors build reported zero warnings and zero errors. Separate Standards and Spec reviews reported no actionable findings. All three local services were healthy, and the [repeatable Docker demo](phase-1-demo.md) completed successfully with one attempt, one source effect and one dispatch audit event. See [implementation status](implementation-status.md) for the concrete run identifiers and seed-only result.

The new in-flight regression initially observed `open` instead of `executing`; execution now persists that transition with the intent/attempt before provider HTTP. Recovery fixtures construct crash-boundary durable states rather than killing a process. Migration tests use fresh PostgreSQL namespaces, not new database-server instances. No production-authentication, distributed exactly-once or LLM-quality claim is made. No additional P01 feature slice remains.
