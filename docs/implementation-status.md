# Implementation status

Updated: 19 November 2026.

## Published repository setup

- Private GitHub repository: https://github.com/tahak134/ResolveOps.
- Default branch: main.
- Initial README, Git ignore/attribute defaults, and documentation index published.
- Four original planning documents published unchanged under docs/.
- Phase 1 was pushed to main through history-preserving merge `964666e`, retaining implementation commit `9777b4c` and all original GitHub setup commits. Publishing the planning documents alone did not mark implementation complete.

## Local Phase 1: complete

| Area | Status |
|---|---|
| .NET SDK, solution, integration-test project, Docker environment | Implemented |
| PostgreSQL migration and deterministic fictional tenant seed | Implemented |
| Create/read case and audit timeline | Implemented |
| Case-request idempotency, including concurrent identical requests | Implemented |
| Input validation and structured errors | Implemented and regression-tested |
| Schema-aware readiness | Implemented and tested against an empty database |
| Canonical original-SKU proposals and development approvals | Implemented locally; 15-minute expiry |
| Durable action intents and execution-attempt ledger | Implemented locally; stable provider key and manual recovery |
| Separate stateful commerce simulator and database | Implemented locally; order/stock/operation persistence |
| Replacement creation and explicit dispatch reconciliation | Implemented locally; resolves only on verified dispatch |
| Append-only messages, origin/actor, idempotent replay and audit references | Implemented locally |
| Version-checked intake commands and persisted command results | Implemented locally |
| Cursor-paged messages and timeline | Implemented locally; preserves timeline array contract |
| Shared core reservations and full proposal re-planning | Later phases, not P01 exit requirements |
| Explicit seeded approval-required proposal and final P01 acceptance | Implemented; repeatable CLI and 74 passing tests |
| Production authentication, authorization, RLS | P03, not implemented |
| Python agent, retrieval, messaging | Later phases |

The first integration test was observed failing with expected 201 versus actual 404 before the case endpoint existed. Four review-driven regression cases were also observed failing before their fixes. All 16 integration cases then passed against PostgreSQL 17, including concurrent identical requests, audit records, restart persistence, invalid input, malformed JSON, and schema-aware readiness.

First-slice checks: standard .NET formatting and verify-no-changes passed; build completed with zero warnings and zero errors; all 16 integration cases passed again after formatting. Both ResolveOps API and PostgreSQL containers reported healthy. The live loopback smoke test returned readiness 200, initial case creation 201, and identical-request replay 200 with the same case ID. Original four planning documents remained byte-for-byte unchanged.

The replacement slice added a separate commerce application/database, migrations, synthetic demo orders, stock/entitlement checks, and an idempotent replacement operation. The manual core workflow builds a canonical proposal from source facts, checks Northstar's 30-day/10,000-cent rules, records an expiring development approval when needed, and commits an intent/attempt before HTTP. Successful creation leaves the case awaiting external dispatch; explicit source reconciliation resolves it. No core transaction spans HTTP.

Missing simulator/manual endpoints were observed failing before implementation. The initial path, approval/dispatch path, and source-committed/lost-response recovery then passed. A malformed-request regression failed with 500 versus expected 400 before its handler fix. An independent Standards-axis review identified a delayed-original-commit recovery race; its regression failed with 409 versus expected 200 before the fix. Retry validation now rechecks the original operation key and preserves uncertainty when no result is confirmed. A focused follow-up Standards review found no remaining actionable issue; the independent Spec-axis review reported no actionable findings in the scoped slice.

Replacement-slice quality gates: formatting and verify-no-changes passed; build completed with zero warnings and zero errors; all 42 tests passed, with integration scenarios using PostgreSQL 17. Tests cover canonical proposals, integer-cent threshold/window boundaries, expiry, stock conflicts, invalid quantities, same/different-key concurrency, tenant scoping, unavailable lookups, restart recovery after a source-committed/lost response, delayed original commit, approval, and verified dispatch. The original four planning documents still match their original SHA-256 hashes.

Live-container verification passed with the API, simulator, and PostgreSQL healthy. A fresh smoke-only synthetic order (not either demo order) completed through the real Docker HTTP path: case `ba2fb66c-1b17-48e8-b40f-0860ce3fa48a`, stable intent `a12c69f2-df0f-4589-b0c2-e9760d15158c`, stock 3 to 2, replaced quantity 1, and replay attempt count still 1. The case waited before dispatch, resolved after source confirmation, and repeated reconciliation left exactly one dispatch audit event. All implementation/documentation updates remain local and uncommitted; no implementation commit, push, or new branch was created.

## Completed interaction slice: case interaction and intake

Added an additive migration for messages, immutable command results, and optional audit reason/reference fields. Message append and intake commands share the replacement workflow's row lock and audit sequence. A matching key replays its persisted result before checking a now-stale version; changed content conflicts. Different commands/messages using the same old case version cannot both commit. Message text is untrusted evidence; no status, actor, approval, or action is inferred from it.

Intake supports start investigation, request information, resume, and escalation before a proposal exists. It does not provide manual resolution or interfere with unknown-action recovery. Investigating cases can enter the existing replacement path; information-waiting cases must resume first. Messages/timeline use exclusive sequence cursors and limits of 1–100 without changing the timeline's array response.

The baseline 42 tests passed. Message and command acceptance tests each failed with 404 before implementation, then both passed. Pagination first failed with 405; intake-to-replacement first failed with 409 before integration. All 61 tests then passed, including invalid input, conflicting keys, same/different-key concurrency, mixed message/command races, stale versions, restart/replay, scoped reads/writes, valid and invalid history paging, and information-wait/resume into replacement. Independent Standards and Spec reviews each reported no actionable findings in the scoped changes.

Final interaction-slice checks passed: formatting and verify-no-changes; warnings-as-errors build with zero warnings/errors; all 61 tests again after formatting; additive migration applied to the live core database. All three ResolveOps containers are healthy. Live smoke case `fb19c3c2-a499-4ce5-ae63-c239d60a406b` completed information intake, three messages, proposal, execution, and verified dispatch at case version 11. Message/command stale-key replays retained their original IDs without reopening the case. Message paging returned sequences 2, then 5 and 11; stock changed from 3 to 2 with one replacement. Neither demo order nor unrelated services were changed. The original four planning-document hashes remain unchanged; no commit, push, or branch was created.

## Completed final slice: P01 acceptance and demo

The .NET demo adds a fresh synthetic order/SKU on each run without resetting previous stock or case records. Core mutations use the public HTTP endpoints. The full run creates a case/message, starts investigation, generates an approval-required proposal, proves premature execution is blocked, records the development approval, executes/replays one intent, waits for dispatch and then resolves through reconciliation. The runner independently verifies core and source records. A separate seed-only option leaves an actual proposal awaiting approval with no action intent or stock consumption. See the [demo runbook](phase-1-demo.md).

The final slice adds 13 test cases, taking the suite from 61 to **74 passed, zero failed**. They cover demo repeatability and recreated hosts, source-price/delivery changes, approval-hash mismatch, integer-cent quantity thresholds, expired-lease recovery before/after source commit, persisted attempts/results, fresh-namespace migration chains and in-flight execution state. The last regression failed with `open` instead of `executing` before the state transition was fixed. Recovery fixtures deliberately construct durable crash-boundary state; migration checks use fresh test-only schemas, not fresh database servers.

Final gates passed: formatting, verify-no-changes, warnings-as-errors build with zero warnings/errors, and the full PostgreSQL test suite. Independent Standards and Spec reviews reported no actionable findings. The original four planning-document SHA-256 hashes are unchanged.

Live Docker acceptance on 29 October 2026 passed with all three services healthy. Case `466cc991-fae8-4768-ac1a-827acb6a05c7` resolved after confirmed dispatch, using proposal `be3d91fa-a96a-4ba6-9f91-6c78b0382eb1`, intent `5d6237f2-4b83-4e27-8f8a-2162d376b302` and external operation `eecc9830-76df-481e-9ea9-a97521d80520`. The stable provider key was `replacement:5d6237f24b834e278f8a2162d376b302`; stock moved 3 → 2, replaced quantity was 1 and replay left attempt count 1. Reconciliation was idempotent with one dispatch audit event.

The live seed-only run also passed: case `be48d228-1f61-4541-bfbb-56b3f21424ec`, proposal `9b3e11d1-058b-4b64-a3f8-0ebecbb23b34`, status `awaiting_approval`, null intent/external IDs, stock still 3, replaced quantity 0 and attempt count 0. The proposal has the normal 15-minute expiry; rerun the command for a fresh inspection fixture.

P01 / R01.1–R01.4 is complete locally; the [completion record](phase-1-completion.md) maps each requirement to evidence. The full proposal revision lifecycle, swaps/refunds, shared core reservations, real sessions/RLS, queue/scheduler, and Python agent are later-phase work. There is no production-authentication or distributed exactly-once claim. Development actors/approvers must be replaced before hosted deployment.

## Phase 2 slice 1: complete locally

The [four-slice plan](phase-2-slices.md) bounds P02. Slice 1 implements source accounting: stable paid-line references, a bounded multi-line read, line-specific refunds/replacements, shared cumulative remedy limits, integer-cent paid-value limits, expected source revisions and atomic ledger/stock mutations. The primary line remains in its original order row; additional lines have their own tenant-qualified rows. The additive simulator migration preserves existing data and operation identities/hashes. Core replacements now exclude refunded units and validate the source operation's kind and exact primary-line identity. No core refund proposal/executor, evaluator control API, agent or real authorization is claimed. Settlement semantics and routes are documented in [simulator accounting](simulator-accounting.md).

The 74-test baseline passed. The first refund test failed with expected 201 versus actual 404 before implementation, then passed. The initial expanded 101-test suite passed; independent Standards review subsequently exposed a same-SKU secondary-line result being accepted by a primary-line intent. A regression constructed the real wrong-line source operation and failed with expected 202 versus actual 200. Explicit line/kind checks now keep that result unconfirmed during both retry and reconciliation. The focused regression passed after the fix, and follow-up Standards review plus the separate Spec review reported no remaining actionable findings.

Final checks passed: **105 tests, zero failed/skipped**, formatting, verify-no-changes and warnings-as-errors build with zero warnings/errors. Tests cover multi-line/shared-SKU balances, same/different keys, mixed remedies through legacy/new routes, cross-order stock races, amount overflow boundaries, stale revisions, absent stock, invalid contracts, read boundaries, restart replay, direct database constraints and upgrading a Phase 1 schema containing an existing dispatched operation. The original four planning-document hashes remain unchanged.

Live Docker verification used fresh synthetic order `phase2-s1-837dc2c034eb46b5b4615c883b905253`. Its final revision was 4: primary line replaced 1/refunded 1 for 3,500 cents with stock 3 → 2; secondary line refunded 1 for 1,200 cents with stock unchanged at 3. Both lines had zero remaining remedy value. Independent ledger query found exactly two refunds totalling 4,700 cents and one replacement. Replaying the secondary refund retained its original identity despite the later revision. Existing fixed demo orders and unrelated services were not changed; no data was reset.

The original Phase 1 CLI also passed against the refreshed live services: case `eb7eb91e-745c-4385-89aa-7f43ba8d1c85` resolved after approval/execution/verified dispatch, intent `2d26bcc8-fa5d-4b3b-88f0-6ebf77bc420b`, source result `c8307ac6-2e1a-4290-b0b8-cdbca61687fa`, stock 3 → 2 and replay attempt count 1.

At the end of slice 1, slices 2–4 remained planned and the work was local/uncommitted. The later completion record below supersedes that historical status.

## Phase 2 slice 2: complete locally

Added immutable evaluator-created scenarios in isolated order/inventory namespaces, a canonical schema-versioned seed/checksum, durable idempotent/versioned clock advances, due dispatch, signed source events and separate delivery projections. Request/precommit faults, 429/503, independent stale stock and genuine post-commit connection aborts are supported. Event delivery can be missing, delayed, duplicated or reversed without changing the authoritative ledger. Controls are disabled by default and require distinct evaluator/signing keys in Development/Testing; bounded metadata, event/delivery and ledger reads are evaluator-only. No reset endpoint, oracle, core event inbox, production auth or global-clock override is claimed. The [control runbook](simulator-controls.md) documents the exact API and counting rules.

The 105-test baseline passed. Clock acceptance failed with expected 201/actual 404, event acceptance with expected dispatched/actual created, and rollback acceptance with expected 503/actual 201 before their implementations. An initial expanded 131-test suite passed. Independent review then exposed malformed requests consuming schedules and a response-fault counter saved only after the business commit. Five malformed-input regressions and an independent EF/PostgreSQL commit-boundary probe all failed as expected (the latter observed counter 0 at the operation commit). Shared syntax validation now precedes visits, and response occurrence/decision are persisted on the operation in the economic transaction. A combined rollback → connection drop → replay regression also passes. Follow-up Standards and Spec reviews reported no remaining actionable findings, including migration/snapshot consistency.

Final gates: **138 passed, zero failed/skipped**; formatting and verify-no-changes passed; warnings-as-errors build had zero warnings/errors. Tests include source rollback and real TestServer aborts for both remedies, persisted/restarted schedules, repeated seed/checksum behavior, stock/source truth, clock races, bounded/delayed/reversed/duplicate/missing deliveries, signatures, disabled/unauthorized controls, weak/reused-key startup denial, private audit-field omission and core unknown-result recovery through the real simulator fault path. Three additive slice 2 migrations preserve legacy balances, identities and hashes. The original four planning-document hashes remain unchanged.

Real TCP smoke used private temporary container `resolveops-slice2-smoke-73cc72f2`, fresh test-only schema `phase2_tcp_73cc72f2`, scenario `5b7e2dd4-4594-49f3-b7ca-49d52d197722`, seed 104 and checksum `124DE89E71710DB35349BAFE787FA9F6046E71857AB5A195A059C273435D5EF5`. Curl observed connection reset (56) after commit; lookup/replay recovered refund `dbd822a8-138a-c8e6-35cb-4f8c25475a1f`. Final source state had exactly one 1,200-cent refund and one replacement, stock 3 → 2, order revision 3, business time `2026-10-20T10:02:00Z` and clock version 3. Canonical events numbered 4; duplicate/reversed delivery produced 5 copies, with delayed shipment released by a second clock advance. An independent OpenSSL HMAC check passed. The temporary container was removed, random credentials were not retained, and the test schema remains as evidence. Host OpenSSL's unrelated TopTracker library conflict was avoided using the SDK container; no host configuration was changed.

The normal API/simulator profile is refreshed and all three services are healthy; an evaluator metadata request returned 404, confirming controls remain disabled. The original Phase 1 CLI passed again: case `17644ebc-6911-4288-bfa2-af58abc57a6e` resolved after approval/execution/verified dispatch, intent `443955f4-7b5d-4d14-83e9-eccb37b9f36b`, source result `6de47b20-dd2a-4f65-b155-5158b9003d2f`, stock 3 → 2 and one attempt after replay. Slices 3–4 (Python runner/oracle, twenty-scenario catalog/final acceptance) remain planned. All Phase 2 changes are local and uncommitted.

## Phase 2 slices 3–4 and P02: complete

Verified 19 November 2026: the independent Python 3.12 runner/oracle, protected applied-fault audit, isolated mounts, twenty versioned development scenario/oracle pairs, bounded concurrent source commands and aggregate reporting complete R02.1–R02.3. All 139 .NET tests and 35 Python tests pass; formatting, strict typing and zero-warning build gates are green. The frozen real-source catalog passed 20/20, and a deliberately wrong 1,000-cent refund was rejected against the 1,200-cent oracle despite a success claim. No model or paid service was used.

Independent Standards/Spec reviews drove failing regressions for malformed numeric reports, every inventory transition (including no-event stock), required-fault evidence, operation reply identity/key/action, clock replay and signed event timestamps. Follow-ups confirmed the fixes. The original Phase 1 CLI is still green and the ordinary runtime excludes oracle files with evaluator controls disabled. See the [evidence and limitations](phase-2-completion.md), [runner runbook](scenario-runner.md) and [catalog result](results/phase-2-development.json). Earlier slice-specific “planned/local” statements above are historical snapshots, superseded by this completion record.

## Git transport

The active checkout is `/home/developer/ResolveOps`; origin uses the authenticated `github-second` SSH alias. The unrelated setup/implementation histories were merged and pushed normally as `964666e`, without rewriting either history or changing the verified Phase 1 tree. The user explicitly authorized committing/pushing completed Phase 2 on 19 November 2026; delivery uses `main`, with no new branch or history rewrite. Subsequent commits/pushes still require explicit authorization.
