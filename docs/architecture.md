# ResolveOps architecture and contracts

Companion to [the specification](spec.md). Decisions below describe the target v1; messaging and persistent recovery are introduced incrementally in [the implementation plan](implementation-plan.md).

## 1. Runtime topology

```mermaid
flowchart TB
    Browser[React operator console] --> Edge[Same-origin reverse proxy]
    Edge --> Core[ASP.NET Core API]
    Core --> Business[(Business database)]
    Worker[.NET background worker] --> Business
    Worker -->|Outbox publish| Broker[RabbitMQ]
    Broker -->|Investigate or resume| Agent[Python agent worker]
    Agent -->|Scoped reads and proposals| Core
    Agent --> AIHTTP[Internal Python retrieval API]
    AIHTTP --> AIData[(AI database with pgvector)]
    Agent --> AIData
    Agent --> Model[Model provider or deterministic fake]
    Core --> Commerce[.NET commerce simulator]
    Worker -->|Execute and reconcile| Commerce
    Commerce --> Simulator[(Simulator database)]
    Commerce -->|Signed events| Core
    Eval[Python evaluation runner] --> Core
    Eval -->|Private reset and fault controls| Commerce
    Core -. OTLP .-> OTel[Aspire dashboard / telemetry backend]
    Worker -. OTLP .-> OTel
    Agent -. OTLP .-> OTel
    AIHTTP -. OTLP .-> OTel
```

One PostgreSQL instance hosts three databases locally: `resolveops_core`, `resolveops_ai`, and `resolveops_sim`. Separate runtime and migration credentials restrict ownership. This is inexpensive process consolidation, not permission sharing. Database-native backups cover each database; there is no distributed transaction across them.

### Deployable processes

| Process | Responsibility | Public access |
|---|---|---|
| `web` / reverse proxy | Serve UI, route browser `/api` calls, TLS in deployment | Yes, authenticated application |
| `core-api` | Identity, tenancy, cases, rules, proposals, approval, tool endpoints, durable action submission | Browser API; internal tool routes restricted |
| `core-worker` | Outbox publishing, action execution/reconciliation, timers, stale-run recovery, ingestion dispatch | No |
| `agent-worker` | Consume run messages, execute/resume LangGraph, report progress | No |
| `ai-api` | Authenticated retrieval, ingestion administration, scoped checkpoint inspection | Internal only |
| `commerce-simulator` | Authoritative synthetic customers/orders/stock/refunds/replacements/events | Internal only |
| `evaluation-runner` | Reset isolated scenarios, trigger work, verify source state | CLI/test job only |

The .NET worker shares application modules with core-api. It is a different entry point, not a second implementation of business logic. The Python worker and API likewise share one package. All tools enter the .NET business modules, except document search which enters the authenticated Python retrieval module.

## 2. Repository layout

Proposed layout when implementation is requested; no scaffolding is created by this plan.

```text
resolveops/
  src/
    dotnet/
      ResolveOps.Api/
      ResolveOps.Worker/
      ResolveOps.Core/           # domain + use cases, organized by feature
      ResolveOps.Infrastructure/ # EF, connector HTTP, messaging
      ResolveOps.Simulator/
    python/
      pyproject.toml
      resolveops_ai/
        api/
        agent/
        retrieval/
        tools/
        persistence/
        telemetry/
      resolveops_eval/
      tests/
    web/
  tests/dotnet/
  contracts/                    # OpenAPI, JSON Schema, shared fixtures
  scenarios/{development,validation,heldout,critical}/
  policies/{northstar,harbor}/
  infra/{compose,deploy}/
  docs/{architecture,adr,runbooks,reports}/
  scripts/
```

Use feature modules for Cases, Proposals, Actions, Policies, Tenancy, Runs, and Integrations. Avoid generic repositories over EF Core and speculative interfaces for every class. Introduce a connector interface when the simulator and a second concrete test/sandbox implementation genuinely differ. Reuse public interfaces in tests rather than testing private implementation details.

## 3. Ownership and authoritative state

| Information | Authority | Important rule |
|---|---|---|
| Tenant, membership, permissions | .NET / core DB | Never derived from model text |
| Case status and action ledger | .NET / core DB | Python reports observations through API |
| Eligibility, thresholds, remaining remedy entitlement | .NET rules plus current commerce facts | Checked again at execution |
| Order, payment/refund result, stock, shipment | Commerce simulator | Core snapshots are evidence, not source truth |
| Documents and publication metadata | .NET document catalog + Python index projection | Current catalog state gates retrieval |
| Embeddings, chunks, retrieval scores | Python / AI DB | Rebuildable from versioned documents |
| Graph progress | Python checkpoint storage | Does not authorize a business action |
| Approvals, clarifications, wakeup signals | .NET / core DB | Survive worker loss |
| Final correctness | Evaluator reading expected outcomes and simulator state | Agent cannot write expectations |

## 4. Core data model

All tenant-owned tables have `tenant_id`. IDs are UUIDs. Created/updated times are UTC. Mutable business rows have a monotonically increasing `version` for optimistic concurrency. Use composite foreign keys that include tenant identity for tenant-owned relationships.

| Table/group | Main fields / relationships |
|---|---|
| `tenants` | name, status, active policy bundle, configured concurrency and budget |
| Identity tables + `tenant_memberships` | user, tenant, role, membership status; unique user/tenant |
| `cases` | tenant, goal, workflow kind, requested resolution, order reference, recorded consent references, status, version, owner, deadline |
| `case_messages` | case, actor, text, origin, source message ID; corrections append |
| `source_snapshots` | case, source ID/revision, retrieved time, content hash, sanitized data |
| `policy_bundles` | tenant, immutable version, supported rule JSON, effective time, status |
| `documents` / `document_versions` | bundle, blob key, content hash, scope, status, index status |
| `proposals` | case, resolution type, canonical payload, payload hash, rules version, evidence refs, source revision, status |
| `approvals` | proposal/hash, approver, decision, expiry, decision reason; immutable decision |
| `action_intents` | case, proposal, business operation key, provider idempotency key, state, expected source revision, external result ID |
| `action_attempts` | intent, attempt number, timestamps, sanitized request/response, result classification |
| `remedy_reservations` | order/item, action, reserved amount or quantity, state; concurrent entitlement accounting |
| `agent_runs` | case, graph/prompt/model/policy versions, state, checkpoint reference, lease/fencing epoch, budget totals |
| `run_signals` | run, increasing sequence, signal type, referenced approval/message/action; consumed watermark |
| `outbox_messages` | event ID, payload, destination, next attempt, delivery status |
| `webhook_inbox` | connector, source event ID, tenant, payload hash, source revision, handling status |
| `usage_reservations` / `usage_events` | run, provider call ID, reserved/actual tokens and cost, pricing version |
| `audit_events` | tenant, actor, case/run/action, event name, time, redacted details |
| `feedback` | case/run, category, correction, review status, linked regression ID |
| `scheduled_checks` | case/action/run, due time, kind, retry count, status |

Required indexes: tenant/status/updated time on cases; tenant/case on histories; due/status for schedules and outbox; tenant/order/item for remedy reservations; unique connector/source-event identity; unique action operation identity; unique provider-call settlement identity. Use bounded cursor pagination; measure queries using EXPLAIN on larger seeded datasets.

### Python-owned persistence

- Documents/chunks: tenant, document-version ID, checksum, position/page/section, text, embedding, search vector, index version.
- Ingestion jobs: document version, requested catalog version, state, error, attempts.
- Checkpoints: native library tables plus an owned run/thread mapping.
- Agent message inbox: message ID, run ID, signal sequence, processing/completed state, attempts.
- Evaluation metadata: experiment ID, scenario checksum, config versions, seed, result references; use a separate evaluation database in hosted or concurrent experiments.

Only one migration system owns each table: EF migrations for core/simulator, Alembic for owned AI tables, checkpointer setup/migrations for native checkpoint tables. Bootstrap extensions and grants with a separate migration credential.

## 5. Business state machines

```mermaid
stateDiagram-v2
    [*] --> open
    open --> investigating
    investigating --> awaiting_information
    investigating --> awaiting_approval
    investigating --> executing
    investigating --> escalated
    awaiting_information --> investigating
    awaiting_approval --> investigating
    executing --> awaiting_external
    executing --> resolved
    awaiting_external --> investigating
    awaiting_external --> resolved
    awaiting_external --> escalated
    investigating --> paused
    paused --> investigating
    open --> cancelled
    investigating --> cancelled
```

This diagram shows common paths, not permission to mutate statuses directly. All transitions cross a .NET use case with an audit reason and expected version. A rejected proposal can lead to a revised investigation or escalation. Cancellation during external uncertainty stops new actions but leaves the action reconciliation job active; the UI must still show that pending outcome.

Run states: `queued`, `running`, `waiting_information`, `waiting_approval`, `waiting_external`, `completed`, `escalated`, `failed`, `cancelled`, `budget_exhausted`. A run and its case are related but not identical. A case may need a new run after a terminal run; a waiting run resumes its original thread and budget.

Action states: `prepared`, `awaiting_approval`, `ready`, `executing`, `succeeded`, `rejected`, `unknown`, `failed`, `cancelled`. A provider timeout after dispatch means `unknown`, not `failed`. Unknown actions retain their entitlement reservation until reconciled.

## 6. Safe business execution

### Proposal and approval

1. Build a canonical typed payload in .NET from model-supplied references. Recompute amounts and remaining quantities.
2. Validate tenant/order relationship, workflow, customer consent, supported policy fields, source revisions, and prior actions.
3. Store proposal + canonical payload hash + evidence + policy version.
4. For approval-required actions, store an immutable approval tied to this hash, expiry, and approver authority.
5. Before execution, reload current facts/rules; reject a changed payload, expired approval, lost permission, or incompatible source change.
6. Reserve remaining refund/replacement entitlement in a transaction before scheduling execution. Never hold a database transaction open over an HTTP/model call.

Both refunds and replacements consume the same affected-item remedy entitlement where relevant; separate cases must not get both for the same unit by racing. Approval cannot override hard identity, already-remedied, or paid-amount constraints.

The operator/evaluator records the requested remedy as a typed case field. If the message leaves it unclear, request clarification. A model cannot convert a replacement-only request into a refund or change the recipient merely because the new operation is otherwise within policy.

### Supported policy configuration

The v1 rules bundle contains: workflow/action allowlist, damage-window days, automatic refund/replacement thresholds in integer cents, alternative-item consent requirement, approval expiry, supported currency, excluded product categories, and permitted escalation outcomes. Separate operational configuration contains run/tool/token/time limits, tenant/global concurrency, and usage ceilings. Validate both against versioned JSON Schemas and reject unknown fields.

Each narrative policy section references the structured rule keys it explains. Publication validation checks declared fields and versions, while human-authored contradiction fixtures test unsupported/ambiguous text. Do not claim automated semantic consistency checking proves all narrative prose agrees with the rules.

### Stable operation identity

An `action_intent` is the durable business intent. Its provider key is derived from the persisted intent ID, never generated on each retry. Re-submitting the same proposal returns its existing intent. A different request cannot bypass prior entitlement by creating a new intent.

Execution steps:

1. Commit validated intent, reservation, audit record, and scheduled work atomically in core DB.
2. A worker claims it, checks cancellation and eligibility again, then calls the simulator with the stable key and source preconditions.
3. Simulator atomically applies stock/payment changes and its idempotency record. Reusing a key with different parameters is a conflict.
4. Core stores the definitive result, or marks uncertainty and schedules reconciliation.
5. Reconciliation queries by operation key; a definitive existing result is recorded. An authoritative not-found permits retry with the same key. An unavailable or ambiguous lookup does not authorize a new operation key.

The simulator also enforces cumulative refund and remedy constraints. This protects the external write even if stock or entitlement changed after .NET validation. There is no claim of distributed exactly-once delivery; the target is one business effect per durable intent and no conflicting remedies under defined concurrency tests.

```mermaid
sequenceDiagram
    participant A as Python agent
    participant C as .NET API and ledger
    participant W as .NET action worker
    participant S as Commerce simulator
    A->>C: Request execution of validated proposal
    C->>C: Commit action, reservation, scheduled work
    C-->>A: 202 with stable action ID
    W->>S: Refund using key derived from action ID
    S->>S: Commit refund and operation record atomically
    S--xW: Response lost
    W->>C: Mark action unknown and schedule reconciliation
    W->>S: Query original operation key
    S-->>W: Original confirmed refund
    W->>C: Record success and wake waiting run
    A->>C: Read canonical action result
    C-->>A: Confirmed outcome, original refund ID
```

## 7. Agent graph and tools

```mermaid
flowchart TD
    Start[Load authorized case and run] --> Gather[Gather facts and relevant evidence]
    Gather --> Decide[Model selects bounded next step]
    Decide -->|Read tool| Guard[Validate schema, scope, budget]
    Guard --> Gather
    Decide -->|Need information| Clarify[Persist clarification request and interrupt]
    Decide -->|Resolution candidate| Validate[.NET validates proposal]
    Validate -->|Needs approval| Approval[Persist approval request and interrupt]
    Validate -->|Allowed| Action[Request durable action execution]
    Action --> Verify[Observe action/source result]
    Verify -->|Waiting| Wait[Persist wait and interrupt]
    Verify -->|Confirmed| Finish[Grounded final report]
    Decide -->|Insufficient evidence or limits| Stop[Escalate or partial report]
```

Allowed tools:

| Tool | Result | Side effect |
|---|---|---|
| `get_case_context` | Goal, messages, known identity, existing actions | None |
| `resolve_order_reference` | Exact/ambiguous/no match | None; names alone do not authorize writes |
| `get_order_facts` | Items, delivery, paid amounts, source revision | None |
| `get_inventory` | Availability/revision for allowed items | None |
| `search_policy` | Scoped current passages + citations | None |
| `get_action_status` | Persisted intent + source outcome if available | Read/reconciliation request, no new remedy |
| `request_clarification` | Durable message request reference | Case communication record only |
| `submit_proposal` | Rejected / approval required / eligible + proposal ID | Persisted proposal |
| `request_execution` | Existing/new action ID and status | Durable command; .NET authorizes |
| `escalate_case` | Handoff reference | Case handoff record |

No model-selected tenant IDs, raw SQL, HTTP URLs, provider credentials, approval creation, or unrestricted functions. Runtime code supplies authenticated context outside tool arguments. All output schemas are validated. One failed structured output may be repaired within the same budget; repeated invalid output stops usefully.

State stores normalized facts with freshness metadata, citations, durable proposal/action IDs, pending signal sequence, and summaries. Bound tool payload sizes. Keep relevant current records and a short history; retrieve older evidence on demand. Generated summaries do not override raw source records.

## 8. Run delivery, concurrency, and recovery

### Dispatch

Core commits run + `run.requested` outbox message together. Publisher sends a persistent message to a durable queue using publisher confirms and mandatory routing; only then marks publication. A crash in between may duplicate delivery.

Use separately routed queues for investigation/resumption and document ingestion, each with explicit retry/dead-letter handling. Limit ingestion concurrency so bulk indexing cannot starve case investigation. Local broker setup is a single-node demonstration; durable queues do not provide multi-node availability by themselves.

Python records message handling state, obtains a per-run execution mutex, and claims the run through core. A duplicate completed message is acknowledged; an incomplete message is recovered, not blindly skipped because an inbox row exists.

Core returns a short-lived run credential with tenant/case/run scope and a fencing epoch. Workers heartbeat. Every mutating internal request checks the current epoch and run state. Serialize graph access per run with a PostgreSQL advisory lock held on a dedicated connection; stale execution must stop on lease loss. A supervisor cancels work on lost lock/heartbeat. Do not permit concurrent graph writes merely because the old lease expired.

Tenant concurrency defaults to 2, global concurrency to 4 for the development machine; configure and measure these. Dispatch fairly across tenants using the persisted queue/admission state, not unbounded model-call fan-out.

### Waiting and resumption

At a durable waiting checkpoint, core records the wait/progress projection and Python marks handling complete before acknowledging the delivery. Approval, clarification, provider events, and timers persist a monotonically sequenced signal and outbox wakeup in core.

Messages carry IDs and sequence references, not authoritative approval text. On wakeup the worker reads canonical core state and processes unconsumed signals. If a wakeup arrives before the graph wait checkpoint exists, preserve the signal for reconciliation; never discard it solely because the graph is not waiting yet.

There is no atomic transaction spanning core state and Python checkpoints. Recovery explicitly reconciles them: inspect checkpoint + canonical signals + action ledger, re-read tool results, and idempotently complete the missing projection. A scheduled stale-run scan recreates missing dispatch work. Partial state must converge under every crash-cut scenario in evaluation.md.

### Retries

- Read operations: eligible network failures/429/503 get bounded exponential backoff with jitter and Retry-After support.
- Business 4xx/eligibility conflicts: no automatic transport retry; return a typed decision.
- Writes: retry only through the durable action identity/reconciliation path.
- Malformed queue messages: dead-letter with a reason, not an infinite requeue loop.
- Transient infrastructure errors: delayed retries with a bounded delivery count; operator-visible failure afterward.
- A secondary model can be added only with tested tool/schema compatibility; no silent model switch during an uncertain write.

## 9. Public API contract

OpenAPI is the source for generated clients. Use RFC-style ProblemDetails with an additional stable `code` and `trace_id`. Contract fixtures validate both C# and Python models. Examples below are design schemas, not implemented endpoints.

| Method/path | Purpose |
|---|---|
| `POST /api/v1/auth/login`, `POST /api/v1/auth/logout`, `GET /api/v1/auth/me` | Identity session |
| `GET /api/v1/tenants` | Authorized memberships |
| `POST /api/v1/tenants/{tenant}/cases` | Create case with an idempotency key |
| `GET /api/v1/tenants/{tenant}/cases` | Cursor-paginated queue |
| `GET /api/v1/tenants/{tenant}/cases/{case}` | Detail/evidence/action projection |
| `POST .../cases/{case}/messages` | Record clarification with origin |
| `POST .../cases/{case}/runs` | Start investigation; return 202 + run ID |
| `POST .../cases/{case}/cancel`, `POST .../takeover` | Stop new automated work; retain reconciliation |
| `GET .../cases/{case}/timeline` | Cursor-paginated audit view |
| `POST .../cases/{case}/proposals` | Operator/manual proposal via same rules as agent |
| `POST .../proposals/{proposal}/decision` | Approve/reject exact proposal hash/version |
| `POST .../proposals/{proposal}/execute` | Submit permitted durable action |
| `GET .../actions/{action}` | Result/unknown state |
| `POST .../policy-bundles` | Validate a draft structured/narrative bundle |
| `POST .../policy-bundles/{bundle}/publish` | Atomically publish catalog state after index readiness |
| `POST .../documents`, `GET .../documents/{document}` | Controlled upload/status and authorized source inspection |
| `POST .../documents/{document}/retire` | Immediately exclude version from retrieval; async index cleanup |
| `GET .../usage`, `POST .../feedback` | Usage, limits, reviewed corrections |
| `POST /webhooks/v1/commerce/{connector}` | Verified source event ingestion |

For tenant-relative paths abbreviated with `...`, use `/api/v1/tenants/{tenant}`. Resource lookups include tenant membership and row scope; unauthorized cross-tenant IDs return a consistent non-enumerating response. Mutations require expected version where stale changes matter. Cookie-authenticated mutations require anti-CSRF protection.

## 10. Internal contracts

Internal routes are not published through the browser reverse proxy.

Run credentials carry issuer, audience, expiry, tenant ID, case ID, run ID, allowed tool names, and fencing epoch. Verify signature/audience/expiry and canonical run state, rather than trusting the claim payload alone. A shared internal worker credential is bootstrap authority only; it is never passed to the model or accepted as an unrestricted browser tenant session.

- `POST /internal/v1/runs/{run}/claim`: authenticated worker, claim epoch, obtain scoped credential.
- `POST /internal/v1/runs/{run}/heartbeat`: renew active ownership.
- `GET /internal/v1/runs/{run}/context`: canonical case, policy, signals, budgets.
- `POST /internal/v1/runs/{run}/progress`: idempotent state/checkpoint reference + consumed signal watermark.
- `POST /internal/v1/runs/{run}/usage/reserve` and `/settle`: reserve/settle a unique paid call.
- `POST /internal/v1/runs/{run}/tools/{tool}`: typed tool operation; no arbitrary tool name dispatch beyond the registered allowlist.
- `POST /internal/v1/search`: Python retrieval; signed run scope verified before tenant filters are applied.
- `POST /internal/v1/ingestion`: authenticated catalog job; only approved blob keys/document versions.

Representative proposal request fields:

```json
{
  "case_version": 4,
  "resolution_type": "refund",
  "order_ref": "order-demo-104",
  "items": [{"order_line_ref": "line-2", "quantity": 1}],
  "requested_amount_cents": 3500,
  "currency": "USD",
  "source_revision": "order-rev-7",
  "policy_bundle_id": "<uuid>",
  "evidence_refs": ["policy:<version>:section-3", "snapshot:<uuid>"],
  "customer_consent_ref": null
}
```

`.NET` validates references and either derives the same amount or returns an amount mismatch; the requested amount is not authority. Proposal responses include the canonical payload/hash and one of `ineligible`, `needs_information`, `needs_approval`, or `eligible`. Execution returns `202` with `action_id` and current state, never a fabricated success message.

Error codes include `tenant_access_denied`, `ambiguous_identity`, `policy_conflict`, `approval_required`, `approval_expired`, `stale_proposal`, `insufficient_stock`, `remedy_already_reserved`, `action_outcome_unknown`, `run_lease_lost`, `budget_exhausted`, and `dependency_unavailable`.

### Event envelope

```json
{
  "message_id": "<uuid>",
  "schema_version": 1,
  "type": "run.resume_requested",
  "occurred_at": "2026-10-20T10:00:00Z",
  "tenant_id": "<uuid>",
  "case_id": "<uuid>",
  "run_id": "<uuid>",
  "signal_sequence": 3,
  "correlation_id": "<uuid>",
  "causation_id": "<uuid>",
  "traceparent": "<w3c-trace-context>",
  "data": {"signal_id": "<uuid>"}
}
```

Event types: `run.requested`, `run.resume_requested`, `document.index_requested`. Core handles simulator events `refund.updated`, `replacement.updated`, `shipment.updated`, `inventory.updated`. Core's own action worker uses persisted scheduled work, not a second business queue protocol. Envelope tenant IDs are routing hints validated against the canonical referenced run/document.

## 11. Simulator contract

The simulator owns a separate ledger and credentials. Only .NET action code has mutation credentials. Python agent credentials cannot reach its admin or mutation routes.

- Read exact customer/order, inventory, shipment, operation by key.
- Create replacement/refund with operation key and source preconditions.
- Atomically enforce cumulative remedy quantity/refund amount and stock availability.
- Return the original outcome on identical-key replay; reject different payloads under the same key.
- Produce signed, versioned events; permit duplicate, delayed, and reversed delivery through test controls.
- Expose reset/seed/advance-clock/set-fault/read-ledger controls exclusively to the evaluator in test/local profiles.
- Keep oracle outcomes outside the simulator's normal commerce responses and outside model context.

The refund ledger, order revision, and stock mutation must be database-backed; a set of static HTTP mocks cannot validate recovery after a successful write.

## 12. Retrieval and document lifecycle

1. Core validates an upload (Markdown or text PDF), stores an immutable blob and catalog checksum, and creates an ingestion request.
2. Python extracts text, preserves section/page references, chunks by headings/paragraphs, and builds embeddings and FTS records.
3. Ingestion is idempotent on tenant/document-version/index-version. A changed embedding model creates a new index version.
4. Core publishes a complete policy bundle only after required index status is ready. Failed ingestion leaves the existing bundle active.
5. Search uses canonical tenant, workflow, applicable effective date, and published document IDs. Query current catalog authority, not an indefinitely cached list of active documents.
6. Use independent FTS/vector candidate lists and reciprocal rank fusion. Start with about 20 candidates each and 5 final passages; tune on validation data. A reranker is optional after measurement.
7. Evidence references are validated for existence and tenant/version scope. An actual citation may still fail to support a claim, so evaluate support separately.
8. Retirement excludes the document immediately through catalog filtering; asynchronous index/blob cleanup respects audit retention.

Cache keys include tenant, active bundle, index/embedding version, query, and retrieval parameters. Do not cache mutable order facts as permanent agent memory. Narrative documents explain policy; structured .NET rules authorize action.

## 13. Isolation and security

- Same-origin browser cookies: HttpOnly, Secure in deployment, appropriate SameSite, CSRF token for mutation; no persistent access token in browser localStorage.
- Tenant membership is checked on every public resource operation. A URL tenant/header alone is not authorization.
- Internal bootstrap credentials identify workers, then scoped credentials bind run, case, tenant, allowed tools, expiry, and fencing epoch. No token is embedded in model messages.
- API and owned retrieval tables use tenant filters plus tested PostgreSQL RLS. Runtime roles are non-owner and lack BYPASSRLS; migration roles are separate. Set tenant context transaction-locally on pooled connections.
- Native checkpoint tables remain private to the trusted Python runtime. Thread IDs are namespaced and mapped to authorized runs; every inspection/resume goes through scoped APIs. Do not claim native checkpoint tables have database-enforced tenant RLS unless compatible policies have actually been added and tested. Stronger per-tenant checkpoint storage is a later isolation option.
- Model output, document text, uploaded filenames, and customer messages are untrusted. Enforce allowlisted tools/paths, schema limits, HTML escaping, and no arbitrary URL fetching.
- Signed webhook bodies verify signature and signed-at tolerance before acceptance. Connector identity determines tenant. Persist event-ID/payload-hash deduplication; quarantine same-ID/different-payload conflicts.
- No public simulator controls, database, broker management UI, Python admin API, or telemetry dashboard. Bind local management ports to loopback.
- Redact credentials and unnecessary customer text from logs/traces. Encrypt transport in deployment and keep secrets outside tracked configuration.
- Cancellation/manual takeover revokes future run mutations. Already-dispatched actions remain visible and are reconciled; cancellation is not a rollback promise.

## 14. Usage, observability, and service behavior

Before a paid call, reserve conservative estimated input/output cost against both run and tenant ceilings. Set maximum output tokens. Settle once with a unique call ID and record pricing/model versions. Unknown provider usage retains a conservative reservation until reconciled; cost already incurred by an in-flight call cannot be cancelled retroactively.

Trace names cover case creation, run dispatch/claim, graph step, retrieval, model call, proposal validation, approval, action attempt, and reconciliation. Attach case/run/action IDs to traces; avoid high-cardinality IDs as metric labels. Record tokens, model latency, tool latency, retries, and sanitized error codes.

Metrics: active/queued runs, case completion/escalation, oldest unpublished outbox message, unknown-action age, waiting-case age, queue retry/DLQ count, budget denials, retrieval latency, model tokens, and source/API error rates.

Health endpoints: liveness tests process responsiveness; readiness tests essential storage/queue connectivity. A model outage marks AI capability degraded and stops new paid calls; it should not make the manual case application unusable. Workers stop accepting work on shutdown and release/reconcile unfinished execution.

Initial non-model API target: p95 below 300 ms on a documented local workload. Queue submission target: p95 below 500 ms when dependencies are healthy. These are local engineering targets, not claimed SLOs. Measure complete agent latency separately from approval/external waiting time.

## 15. Deployment, operations, and recovery

### Local

Compose profiles: `core` (web/API/simulator/Postgres), `ai` (Python API/worker), `async` (RabbitMQ/core worker), `observability`, and `evaluation`. Start with only core. Use fake-model mode for default smoke tests. Name project/ports distinctly to avoid existing applications. Never reset a shared volume as part of a scenario; evaluation gets its own isolated database and Compose project.

The early direct-invocation profile runs one case at a time. In the final async profile, run acceptance/ingestion requests return after durable persistence. First implement bounded polling for progress; the browser never holds an HTTP request open for the lifetime of an approval or shipment wait.

### Initial hosted demonstration

One AWS EC2 machine runs pinned containers behind a TLS reverse proxy. Expose only the application entry point. Store documents/backups in a private S3 bucket through an instance role; use an explicit demo quota and disabled public registration. Keep simulator faults/admin controls inaccessible to browser users. Persist a shared ASP.NET Data Protection key ring for cookie continuity across restarts.

This deployment has a single-machine failure domain. Managed RDS/broker, ECS, multiple API replicas, shared distributed rate limits, and load-balanced deployment are later options after actual workload evidence; do not advertise the first deployment as highly available.

### Release procedure

1. Run contracts, deterministic tests, critical scenarios, and offline smoke tests.
2. Run paid validation/held-out evaluations only when model changes or a release warrants them.
3. Build versioned images and record config/prompt/index versions.
4. Back up storage; run one migration job, never concurrent startup migrations from all replicas.
5. Use backward-compatible expand/contract changes; preserve old policy/index versions during transition.
6. Drain workers, deploy API/worker/AI images, and run an end-to-end smoke case.
7. For regression, stop new agent work, preserve the action ledger, restore the previous compatible image, and reconcile uncertain operations. Do not blindly roll back a database containing completed external effects.

### Backup and retention

Back up core + AI databases and versioned document blobs. Broker contents are not the only record of work: outboxes, run/signal records, and checkpoints support reconstruction. Retain active case/action records; start with 30-day detailed trace retention for synthetic data and a configurable checkpoint cleanup policy that never removes active waits.

Restore into an isolated environment with outbound action execution disabled. Verify ledger consistency, canonical policy versions, documents, and waiting checkpoints, then reconcile against the simulator before enabling mutations. Test loss of the AI index separately: rebuild it while retaining core business authority. Record backup age and measured restore time; no untested RPO/RTO claim.

Required runbooks: start/seed/reset evaluation; rotate credentials; pause tenant/run; inspect unknown action; recover stale run; drain dead-letter queue; replay an event safely; rebuild index; restore backup; roll back compatible images; inspect trace and budget exhaustion.

## 16. Principal risks and deliberate limits

| Risk | Decision |
|---|---|
| Two languages increase operational complexity | One .NET application, one Python package, shared contracts; do not duplicate rules |
| Agent/native checkpoint and core projections diverge | Persist signals and reconcile; test crash cuts explicitly |
| Synthetic scenarios overstate generalization | Hold out families; publish limitations; no real-adoption claims |
| Policies are inconsistent | Versioned bundles; structured authorization; contradiction escalation |
| Trusted shared worker sees multiple tenants | Scoped tools, RLS for owned data, private checkpoints; document checkpoint isolation limit |
| Model costs or dependencies change | Locked configs, conservative reservations, actual usage reports |
| Scope grows into an e-commerce platform | Two workflows and a minimal stateful simulator only |
