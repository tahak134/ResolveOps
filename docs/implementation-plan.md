# ResolveOps end-to-end implementation plan

Read [specification](spec.md), [architecture/contracts](architecture.md), and [evaluation design](evaluation.md) alongside this backlog.

## 1. Build order and effort

Build the deterministic business workflow first, retrieval second, the agent third, and distributed recovery fourth. Extract a toolkit only after the application works. No external users or personnel are required for these milestones.

Estimates assume one developer with Python/backend familiarity who is learning C#. They include implementation and verification, not just feature coding.

| Phase | Work | Focused hours | Depends on | Exit artifact |
|---|---|---:|---|---|
| P00 | Decisions, tooling, contracts, skeleton | 8–12 | None | Reproducible local skeleton |
| P01 | First .NET business vertical slice | 24–32 | P00 | Manual replacement workflow |
| P02 | Stateful simulator + scenario oracle | 24–32 | P01 | Both workflows with deterministic outcomes |
| P03 | Identity, tenant access, first console | 16–24 | P02 | Authenticated two-tenant manual application |
| P04 | Versioned documents + retrieval | 24–32 | P03 | Evaluated tenant-scoped search |
| P05 | Tool-using Python agent | 24–36 | P04 | End-to-end agent baseline comparison |
| P06 | Messaging, action recovery, persistent execution | 32–44 | P05 | Crash/duplicate/unknown-result recovery |
| P07 | Approval/resume UI, monitoring, feedback | 20–28 | P06 | Complete operator workflow |
| P08 | Held-out evaluation, isolation, performance | 24–32 | P07 | Reproducible release report |
| P09 | Deployment, restore drill, portfolio package | 16–24 | P08 | Releasable demonstration |
| **Total** | | **212–296** | | |

Allow roughly 15–20% contingency for C# learning, SDK behavior, and debugging: approximately **250–360 hours**, or about **17–24 weeks at 15 hours/week**. Re-estimate after P02 and P05 using actual time. Dates are not commitments; completion gates determine readiness.

Release A = P00–P03. Release B = P04–P05. Portfolio v1 = P06–P09. An independent local release is useful even if hosted deployment is deferred.

## 2. Work package conventions

Each ticket ends with a runnable demonstration or test. Tasks may be tracked locally in Markdown; creating a branch, committing, pushing, opening a PR, or publishing a tracker issue requires a separate user instruction.

The commands and task names below are proposed interfaces to implement. They do not exist yet.

## P00 — Decisions and environment

### R00.1: Record architecture decisions

- Create ADRs for language ownership, source authority, one-agent design, two workflows, simulator-first evaluation, and delayed introduction of messaging.
- Define scope limits and the definition of a correct refund/replacement.
- Write the first five hand-authored scenarios before model integration.
- Acceptance: a reader can identify what .NET, Python, and the simulator each own and what resolves a case.

### R00.2: Bootstrap local modules

- Pin .NET 10 SDK in global.json; create API, worker, core/infrastructure, simulator, and test projects as needed, not empty abstraction projects.
- Create Python uv project with FastAPI/Pydantic/pytest, and React/Vite TypeScript app.
- Add package locks, format/lint commands, environment template with placeholders, and port map.
- Configure PostgreSQL/pgvector container, separate databases/credentials, and health checks.
- Acceptance: fresh clone/environment can start required processes and connect to storage using documented steps.

### R00.3: Define contract fixtures

- Add OpenAPI/JSON Schemas for case, proposal, action result, error, event, and scenario.
- Add valid/invalid shared fixtures and contract-version policy.
- Generate clients only from reviewed contracts; do not manually maintain divergent C# and Python payloads.
- Acceptance: the same fixtures validate in both languages; incorrect amounts/types/unknown action types fail.

## P01 — First .NET vertical slice

### R01.1: Implement case persistence

- EF Core migrations for case, case messages, proposal, action intent/attempt, audit, and minimal tenant seed.
- Model money, status transitions, and concurrency versions explicitly.
- Add create/get case and timeline endpoints with bounded responses.
- Acceptance: invalid transitions fail, persisted state survives restart, and a case has an audit history.

### R01.2: Implement a minimal stateful simulator

- Separate simulator application/database with one delivered order, one SKU, and stock.
- Add order read, replacement creation, operation lookup, and stable-key behavior.
- Acceptance: a replacement decrements stock once; retry returns its original identity.

### R01.3: Execute a manual replacement

- Implement .NET structured rules and canonical proposal construction.
- Add proposal validation and a durable action-intent ledger.
- Initially execute with a single local worker/explicit manual trigger; no messaging or model dependency.
- Seed an approval-required proposal and permit a development-only manual approver identity until P03 installs real sessions. The development shortcut must be removed/disabled before any hosted environment.
- Acceptance: one case progresses to replacement dispatched through simulator events or explicit source-status checking; invalid quantity and duplicate operation tests pass.

### R01.4: Test business invariants

- xUnit for policy arithmetic/eligibility; WebApplicationFactory + real test PostgreSQL for API/persistence behavior.
- Check stock/source conflict, amount/quantity validation, duplicate keys, and persisted action result.
- Acceptance: no test relies solely on a mocked success response to assert a business effect.

## P02 — Complete simulator and oracle

### R02.1: Add refund and remedy accounting

- Orders with multiple paid lines, partial refunds, replacements, and cumulative entitlement checks.
- Conditional source revisions and stock checks.
- Database transaction around each simulator operation plus its idempotency record.
- Acceptance: simultaneous requests cannot exceed refundable value or remedy the same unit twice.

### R02.2: Add faults and clock controls

- Faults before commit, after commit/before response, temporary 429/503, stale stock, missing events, duplicate/reversed events.
- Advance business clock and emit deterministic shipment/refund events.
- Restrict reset/fault/ledger routes to the evaluator in local/test profiles.
- Acceptance: a test can reproduce the exact same fault schedule from a seed and checksum.

### R02.3: Implement scenario runner and oracle

- Seed isolated state, submit a manual resolution, drive permitted events, then inspect authoritative state.
- Accept multiple valid outcomes where appropriate; enforce prohibited actions independently.
- Initial catalog: 20 development scenarios including both workflows and unclear cases.
- Acceptance: a deliberately wrong refund is detected even if the application reports success.

## P03 — Identity, tenancy, manual console

### R03.1: Add real local identity

- ASP.NET Identity, login/logout/current user, tenant memberships, and operator/approver/admin roles.
- Same-origin proxy and anti-CSRF protection. Seed separate accounts for both tenants.
- Restrict public registration and remove development identity bypass from normal operation.
- Acceptance: no session, wrong role, wrong tenant, expired session, and cross-tenant record tests behave correctly.

### R03.2: Enforce data access

- Tenant-aware lookups and composite tenant foreign keys.
- RLS on owned tenant tables with separate non-owner runtime roles and transaction-local context.
- Test pooled connection reuse across two tenants.
- Acceptance: direct runtime-role queries cannot read/write another tenant's owned records; API resource enumeration is blocked.

### R03.3: Build manual console

- Login/tenant switch, case queue/detail, order facts, proposal, decision, action state, and audit timeline.
- Cursor pagination, loading/error/empty states, and stale-view refresh after conflicts.
- Acceptance: both workflows can be completed through the browser without Python or model access.

**Release A demonstration:** sign in as each tenant, attempt the same request under different policies, approve one action, and verify source state.

## P04 — Retrieval and policy publication

### R04.1: Create policy corpus

- Two fictional businesses with versioned rules and roughly 10–20 documents/versions total: returns, replacements, exclusions, approvals, escalation, and superseded guidance.
- Define known policy contradictions and date-sensitive questions.
- Core catalog stores checksums/effective dates/publication state; structured policy config stays authoritative.
- Acceptance: every expected rule has an explicit source and corresponding deterministic rule test.

### R04.2: Implement idempotent ingestion

- Markdown and text-PDF extraction, heading-aware chunks, page/section metadata, embedding generation, FTS indexes.
- Separate document/index versions, retry records, and failed-ingestion status.
- Use local immutable files first; add S3 only during hosted packaging.
- Acceptance: retry does not duplicate chunks; incomplete indexing cannot replace an active policy bundle.

### R04.3: Build and measure search

- Exact tenant/version filtering, FTS, vector search, reciprocal rank fusion, and citation references.
- Evaluate keyword/vector/hybrid using the retrieval split in evaluation.md.
- Validate document retirement, stale cache invalidation, and unauthorized citations.
- Acceptance: publish a baseline table; choose hybrid only if justified by measured quality/cost. Add a reranker only in a separate measured experiment.

## P05 — First Python agent

### R05.1: Build typed tools and model boundary

- Implement the small registered tool set from architecture.md using generated clients and run-scoped context.
- Add fake-model scenarios and one real provider integration; validate structured output and bounded payloads.
- Emit model/tool telemetry from the first integration.
- Acceptance: unknown tools/arguments fail; model text cannot choose a tenant, approve an action, or execute raw HTTP/SQL.

### R05.2: Implement one bounded graph

- Context -> evidence/investigation -> proposal -> action observation -> final report, with clarification/escalation exits.
- Start one case at a time using direct internal invocation and a manual resume path.
- Persist progress from the start of agent development, then prove interruption recovery in P06.
- Record plan summaries, evidence IDs, action IDs, limits, and version metadata.
- Acceptance: different cases use different tool sequences and unanswerable cases stop with a useful explanation.

### R05.3: Build fair baselines

- B0: fixed deterministic manual/rule flow for supported cases.
- B1: fixed retrieval-assisted flow with the same model/tools where applicable.
- B2: dynamic agent.
- Acceptance: compare outcomes and total paid usage on identical reset states; do not silently give one variant additional facts or permissions.

**Release B demonstration:** one automatic success, one clarification, one escalation, citations, traces, and a baseline report. Human waiting can still be driven through a basic endpoint before P07 polish.

## P06 — Durable orchestration and action recovery

### R06.1: Outbox and broker dispatch

- Core run/outbox transaction, .NET publisher, RabbitMQ durable queue, confirms, mandatory routing, bounded delayed retries, and dead-letter visibility.
- Python inbox completion state with safe recovery of incomplete processing.
- Acceptance: kill publisher after broker confirmation/before outbox update; duplicate dispatch still starts one effective run.

### R06.2: Run ownership and checkpoints

- PostgreSQL checkpointer, core run leases/fencing, advisory execution mutex, heartbeat/cancellation, and stale-run sweeper.
- Persist wakeup signals and reconcile checkpoint/core projection gaps.
- Version the graph so old checkpoints are drained or migrated deliberately before incompatible releases.
- Acceptance: two workers cannot concurrently mutate one run; a stale worker loses action authority.

### R06.3: Action uncertainty and reconciliation

- Action-intent/reservation transaction, execution worker, stable provider key, provider operation lookup, and delayed reconciliation.
- Preserve reservations while outcome is unknown; resolve authoritative not-found versus unavailable lookup differently.
- Acceptance: response-lost-after-refund, worker-crash-after-source-commit, and concurrent refund/replacement tests pass.

### R06.4: Budgets and admission

- Run/tenant cost reservations, unique usage settlement, tool/model/action limits, active-time accounting, loop detection, tenant/global concurrency.
- Acceptance: waiting/resume does not reset budgets; concurrent calls cannot each spend the same remaining allowance; unknown provider usage is visible.

## P07 — Complete operator workflow

### R07.1: Approvals and clarification resumption

- Approve/reject exact payload, expiry, version conflicts, recorded customer consent, and canonical resume signals.
- UI shows what will change, why approval is required, and what evidence supports it.
- Acceptance: changing amount, item, policy, permission, or source state causes revalidation rather than silent execution.

### R07.2: External-event monitoring and takeover

- Verified signed webhooks, inbox deduplication, source revision ordering, reconciliation timers, and stalled-case notifications in console.
- Cancel/pause/takeover stops new agent actions while tracking already-dispatched operations.
- Acceptance: lost webhook is repaired by a status check; an old event cannot reopen a completed case accidentally.

### R07.3: Feedback, usage, and source inspection

- Feedback categories/review queue, per-tenant usage, run budget display, evidence links, authorized document inspection, and actionable failure screens.
- Use bounded polling first; streaming updates are optional.
- Acceptance: one correction becomes a reviewed regression fixture without modifying policy automatically.

## P08 — Evaluation and hardening

### R08.1: Freeze benchmark splits

- Expand scenario catalog, add held-out families and policy variations, checksum manifests, and independent acceptable-state assertions.
- Run repeated real-model trials only on bounded batches with explicit spend configuration.
- Acceptance: scenario definitions and result files record exact data, graph, policy, model, and prompt versions.

### R08.2: Critical security/recovery suite

- Execute every critical scenario in evaluation.md against actual runtime database roles and HTTP interfaces.
- Include malicious retrieved text, forged scope, expired approval, stale-worker attempts, and cross-tenant connection reuse.
- Acceptance: all deterministic safety assertions pass; native checkpoint storage's documented isolation limits are represented accurately.

### R08.3: Performance and diagnostics

- Seed enough records to inspect database indexes; test API and worker load separately from model generation.
- Measure queue delay, active execution latency, model/tool costs, oldest outbox/unknown-action age, and graceful shutdown.
- Trace a defined failed case without printing secrets or dumping entire prompts.
- Acceptance: report configuration/hardware and bottlenecks; optimize only measured problems.

### R08.4: Publish local reports

- Compare B0/B1/B2 and retrieval variants; include failures, escalation trade-offs, denominators, and uncertainty.
- Make a report-export task that cannot overwrite scenario ground truth.
- Acceptance: a reader can reproduce the result and see where the agent underperforms the simpler workflow.

## P09 — Packaging, operations, and release

### R09.1: Container and task interfaces

- Multi-stage non-root images, startup checks, separate migration job, pinned dependencies, and fake/live profiles.
- Implement documented tasks equivalent to: start, migrate, seed-demo, smoke-offline, evaluate, evaluate-live, report, backup, and restore-isolated.
- CI runs format/lint, build/typecheck, contract tests, deterministic tests, and critical offline scenarios.
- Acceptance: fresh machine instructions work without inherited local secrets or data.

### R09.2: Optional hosted demonstration

- Create deployment instructions for a TLS-protected EC2/container setup, private S3 blobs/backups, restricted ports, stable cookie keys, and explicit model/demo quotas.
- Actual provisioning/deployment happens only when requested; this plan authorizes neither purchases nor deployment.
- Acceptance: hosted smoke case works if deployed; otherwise local release remains documented and complete.

### R09.3: Restore and failure documentation

- Restore backups into a separate environment with mutations disabled, verify case/action/document state, and reconcile source outcomes.
- Document failed ingestion, source outage, dead-letter handling, unknown refund, worker crash, rollback, and model budget exhaustion.
- Acceptance: record measured restore results and a failed-case trace walkthrough.

### R09.4: Portfolio package

- README: problem, screenshot/demo, architecture, quick start, measured report, supported workflows, and limitations.
- ARCHITECTURE.md + ADRs; evaluation instructions; two factual incident/failure analyses.
- Five-minute demo: successful case, different tenant policy, approval, lost response recovery, report.
- CV bullets use actual benchmark denominators and explicitly identify synthetic evaluation.
- Acceptance: every performance or reliability claim links to an experiment, test, or recorded result.

## 3. First-week task list

If available time is less than assumed, treat this as the first 12–15 focused hours rather than a calendar promise.

1. Read C# types, records, nullability, collections, exceptions, and async basics while creating the API.
2. Pin the SDK and create the solution with one API/test pair; add worker/simulator entry points when their first use case exists.
3. Start an isolated PostgreSQL instance/project; apply a first migration.
4. Seed one tenant, one delivered order, and a small inventory.
5. Implement create/get case and the simulator order read.
6. Specify a canonical replacement action and stable operation key.
7. Make that action change simulator state exactly once under replay.
8. Add one invalid-quantity and one duplicate-action test.
9. Write five scenario definitions and their expected source-state checks.
10. Document reset/start/test instructions and one architecture decision.

Do not start by building a polished dashboard, generic workflow engine, multiple agents, or a vector-search abstraction. The first milestone is a reliable business operation and a way to verify it.

## 4. .NET learning progression

| When | Learn through implementation |
|---|---|
| P00–P01 | C# types/nullability, records, async/cancellation, dependency injection, routing, configuration |
| P01–P02 | EF Core migrations, transactions, optimistic concurrency, HttpClientFactory, typed errors |
| P03 | ASP.NET Identity, authorization handlers, cookies/CSRF, resource scoping |
| P06 | BackgroundService, graceful shutdown, broker client, outbox, idempotency/reconciliation |
| P07–P09 | OpenTelemetry, integration tests, deployment configuration, data protection, operational diagnostics |

Use Python for model/retrieval/ML experimentation. Do not reimplement LangGraph in C# or make .NET a thin HTTP wrapper merely to list it on a CV.

## 5. Optional follow-on deliverables

### Reliability toolkit: roughly 16–24 additional hours

Extract reusable scenario schema, fault schedule, recorded-response replay, assertions, and reporting. Support ResolveOps plus a second small tool-using example before claiming general applicability. Keep the .NET simulator as a concrete demonstration of cross-language testing.

### ML companion: roughly 24–40 additional hours

Add a TF-IDF/logistic case classifier, entity-matching evaluation, and recurring-issue clustering. Split by template/entity family to prevent leakage. Compare cost/quality with the LLM path. Synthetic results prove implementation behavior, not business predictive validity.

### Second application: document casework

Reuse identity, approval, audit, and deployment patterns; .NET owns cases/requirements/deadlines, Python owns extraction/reconciliation/retrieval. Plan it after ResolveOps v1; do not build a generic platform in advance.

## 6. Stop/go rules

- If the simulator cannot detect a wrong business action, fix the oracle before adding agent complexity.
- If retrieval fails, inspect corpus/filters/chunks before adding a stronger model or reranker.
- If the agent does not improve outcomes on adaptive cases, keep the fixed workflow for those cases and document the trade-off.
- If recovery produces duplicates, block release even when aggregate model accuracy looks good.
- If scope threatens the schedule, defer ML, hosted deployment, streaming UI, and a second connector; retain core action safety and truthful evaluation.
- Revisit estimates after each release gate; do not silently relabel incomplete recovery work as a completed production system.
