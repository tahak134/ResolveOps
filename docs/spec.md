# ResolveOps: Multi-Tenant Customer Operations Agent

Implementation specification · 20 October 2026 · Status: ready to build in phases

## Reading order

1. This specification: product scope, behavior, acceptance criteria, and stack.
2. [Architecture and contracts](architecture.md): ownership, persistence, execution, APIs, events, and deployment.
3. [Implementation plan](implementation-plan.md): ordered work packages, dependencies, estimates, and first-week tasks.
4. [Evaluation and scenario catalog](evaluation.md): benchmark design, fault injection, release gates, and reporting.

This is a plan, not an implemented application. No application scaffolding, branch, commit, push, deployment, external messaging, or paid resource provisioning is part of producing these documents.

## 1. Product and constraints

ResolveOps investigates customer cases and completes permitted resolutions across policy documents and a commerce API. Its interface is an operator console with cases, evidence, approvals, action results, and operational history.

The primary goal is to demonstrate reliable, bounded agent execution over a real transactional application. Retrieval, classification, and language generation are supporting capabilities.

Development and evaluation are independent: one developer acts as operator, approver, and evaluator using separate seeded identities. A stateful commerce simulator replaces external merchants, payment processors, carriers, and customer-support systems. One hosted model API is optional for paid evaluations; deterministic fake responses support offline development and CI.

Assumptions:

- Existing Python/backend familiarity; C#/.NET is a learning objective.
- Local Linux development with Docker and an ordinary development computer; no GPU requirement.
- Synthetic businesses, customers, purchases, and policies; no employer or production data.
- Two explicitly supported workflows, two fictional tenants, one currency: USD.
- Monetary business amounts use integer cents; timestamps use UTC ISO 8601; IDs use UUIDs.
- The simulator stores paid line-item amounts after discounts. Shipping, tax, currency conversion, and partial-cent allocation are excluded from v1.
- A scenario-controlled clock supports business deadlines; actual UTC remains authoritative for authentication expiry and security checks.
- Initial hosted deployment is a demonstration on a single machine, not a claim of high availability or real customer adoption.

## 2. Release boundaries

### Release A: deterministic business application

An operator can open a case, inspect an order, propose a resolution, approve where required, execute it, and see the verified result. The simulator and outcome checker work without an LLM.

### Release B: evaluated agent application

A Python agent uses retrieval and tools to investigate the same cases, request missing information, submit proposals, and observe results. Baseline comparisons and held-out evaluation exist.

### Release C: portfolio v1

Persistent execution, message delivery, approval resumption, tenant isolation, recovery, budgets, feedback, telemetry, and deployment runbooks are complete. A reproducible evaluation report and demonstration cover success and failure cases.

### After portfolio v1

Extract the scenario/reliability toolkit; add a focused ML extension; optionally add a real sandbox connector. These are separate milestones, not prerequisites for the first working application.

### Explicitly out of scope for v1

- Real payments, real emails/SMS, real merchant accounts, or real customer outreach.
- General-purpose agents, arbitrary code execution, arbitrary SQL, or unrestricted browsing.
- A multi-agent team, custom workflow DSL, connector marketplace, or configurable platform builder.
- OCR, image-based damage verification, voice, multilingual support, or large-scale document ingestion.
- Predictive churn/lead scoring without outcome labels; business-validity claims from synthetic data.
- Kubernetes, multi-region availability, Kafka, fine-tuning, GPU hosting, and a second vector database.
- Full e-commerce functionality, accounting, chargebacks, tax, shipping-label purchases, or inventory forecasting.
- Automatic policy changes, prompt changes, or permission changes from user feedback.

## 3. Personas and user stories

Roles are tenant-scoped. One person may use multiple seeded accounts during independent testing, but the application still enforces the roles.

1. As an operator, I want to sign in and choose an authorized business, so that I work only on permitted records.
2. As an operator, I want to create a case from a customer request, so that its goal and relevant order can be investigated.
3. As an operator, I want ambiguous customer/order matches surfaced, so that the system does not guess the recipient of an action.
4. As an operator, I want to inspect order, delivery, stock, and earlier resolution records, so that I understand the evidence.
5. As an operator, I want to start an investigation, so that routine evidence gathering and resolution preparation can be automated.
6. As an operator, I want source-linked explanations, so that I can verify material claims.
7. As an operator, I want missing information requested specifically, so that I know what must be supplied next.
8. As an operator, I want to record a customer clarification with its origin, so that processing can resume without pretending an external reply was received.
9. As an approver, I want to review the exact proposed item, quantity, amount, and evidence, so that approval is meaningful.
10. As an approver, I want to approve or reject a proposal, so that exceptions receive explicit judgment.
11. As an approver, I want changed or expired proposals to require a new decision, so that old approval cannot authorize a different action.
12. As an operator, I want to see uncertain external results, so that I do not retry a completed refund manually.
13. As an operator, I want interrupted work to resume, so that a worker restart does not lose progress.
14. As an operator, I want to cancel agent work or take over, so that automation can stop while outstanding external actions are reconciled.
15. As an operator, I want unresolved or unsupported cases escalated with evidence, so that safe stopping still produces a useful handoff.
16. As an operator, I want cases waiting on shipping or refunds monitored, so that stalled resolutions are surfaced.
17. As a tenant administrator, I want versioned policies and action thresholds, so that behavior can differ between businesses without forks.
18. As a tenant administrator, I want document publication and retirement reflected in search, so that obsolete material is not presented as current authority.
19. As a tenant administrator, I want usage and spend limits, so that automated work remains bounded.
20. As an operator, I want to flag an incorrect answer or resolution, so that the issue becomes a reviewed regression case.
21. As an engineer, I want an end-to-end trace, so that a failure can be diagnosed across API, model, tool, and worker activity.
22. As an evaluator, I want to reset and replay scenarios, so that baseline and agent runs can be compared fairly.
23. As an evaluator, I want to inject failures and verify final state, so that recovery is tested beyond successful responses.
24. As an evaluator, I want development and held-out results separated, so that tuning does not invalidate reported performance.
25. As an administrator, I want retention and deletion controls for stored evidence, so that unnecessary data does not accumulate.
26. As an engineer, I want a documented backup and restore procedure, so that persistence can be demonstrated rather than assumed.

## 4. Workflow definitions

### W1: damaged-item replacement

Input: customer description, an order reference where available, affected items, and requested outcome.

Process:

1. Resolve identity and exact order; request clarification if ambiguous.
2. Load delivered items, paid quantities, previous remedies, and current source revision.
3. Retrieve applicable policy evidence and read structured eligibility rules.
4. Check original-SKU stock. Alternative-SKU substitution requires recorded customer consent.
5. Submit a replacement proposal. The .NET policy module decides eligibility and approval requirements.
6. Execute an authorized action using a stable action identity.
7. Confirm replacement creation and wait for simulated dispatch.
8. Resolve the case only when the workflow's dispatch criterion is verified. Creation alone means awaiting external progress.

Branches: missing order/item, out-of-window request, unavailable stock, alternative declined, stale stock, prior replacement, conflicting policy evidence, approval rejection, or source outage.

### W2: refund exception

Input: customer request, order/item reference, quantity or requested amount, and context.

Process:

1. Resolve identity and order.
2. Read paid line amounts, previous refunds, and pending/uncertain actions.
3. Retrieve the applicable evidence and evaluate structured rules.
4. Calculate remaining refundable amount in .NET; never accept model arithmetic as authoritative.
5. Submit a proposal and obtain approval if required.
6. Execute once per persisted action intent.
7. If the provider response is uncertain, reconcile using the same operation identity.
8. Resolve only when provider state confirms the intended refund.

Branches: earlier full/partial refund, currency mismatch, amount mismatch, missing information, stale proposal, conflicting simultaneous requests, rejected refund, and timeout after provider success.

### W3: ongoing monitoring, a limited extension of W1/W2

The .NET scheduler checks persisted deadlines for waiting cases and unknown actions. It performs inexpensive status reads first. Only new evidence or an unresolved decision wakes the agent. Reminders appear in the console; there is no real email/SMS integration.

## 5. Fictional tenant configurations

These are portfolio fixtures, not legal or commercial recommendations.

| Rule | Northstar Goods | Harbor Home |
|---|---|---|
| Standard damage window | 30 days after delivery | 14 days after delivery |
| Automatic refund threshold | Up to 5,000 cents, within eligibility rules | Up to 2,000 cents, within eligibility rules |
| Original-SKU replacement | Automatic up to 10,000 cents of covered item value | Approver required |
| Alternative-SKU replacement | Customer consent and approver required | Customer consent and approver required |
| Above-threshold eligible action | Approver required | Approver required |
| Ineligible request | Escalate; approval does not override hard constraints | Same |

Policy publication creates a versioned bundle: structured rules plus linked narrative documents and an effective date. Only supported rule fields are editable. There is no general scripting language. If narrative and structured rules conflict, block automatic action and escalate for correction. Execution always revalidates against the currently applicable structured rules.

## 6. Technical choices

| Area | Decision |
|---|---|
| Business application | C# with .NET 10 LTS and ASP.NET Core |
| Business database access | EF Core 10 with a compatible Npgsql provider |
| Python runtime | Python 3.12; lock dependencies and verify compatibility at bootstrap |
| AI HTTP interface | FastAPI and Pydantic; internal access only |
| Agent execution | LangGraph, one agent, PostgreSQL-backed checkpoints |
| Relational/retrieval storage | PostgreSQL 17 with a compatible pgvector image; keyword search via PostgreSQL FTS |
| Python database access | psycopg; Alembic for owned relational tables; library setup for checkpoints |
| Messaging | RabbitMQ 4.x, .NET RabbitMQ.Client, Python aio-pika; introduced after the first working slice |
| Operator UI | React, TypeScript, Vite, TanStack Query, React Router |
| Browser authentication | ASP.NET Core Identity cookies through one browser origin; CSRF protection for mutations |
| Worker authentication | Authenticated internal bootstrap plus short-lived run-scoped credentials |
| Telemetry | OpenTelemetry SDKs, JSON logs, standalone Aspire dashboard locally |
| Tests | xUnit, ASP.NET WebApplicationFactory, Testcontainers, pytest, Playwright |
| Packaging | uv for Python; dotnet CLI; npm with lockfile for UI |
| Development/deployment | Docker Compose; optional AWS EC2 demonstration deployment |
| CI | GitHub Actions when repository/remote setup is explicitly requested |

Pin tested SDKs, packages, container tags/digests, and lockfiles during implementation. Do not assume untested latest versions are compatible. No model/version is prescribed here: choose a supported tool-calling model during the first paid evaluation and record provider/model identifiers in every report.

## 7. Bounded autonomy and memory

The outer execution structure is explicit: establish context, collect evidence, choose a next step, validate, request action, verify, report. Inside investigation, the model may select allowed tools, change its search, request clarification, or stop. It cannot change permissions or authoritative rules.

Initial configurable limits, to tune after measurement:

- 12 model calls and 25 tool invocations per run across all resumes.
- 120 seconds of active agent work per run; waiting for people/external events is excluded.
- At most 3 attempts for eligible transient operations, including the first attempt.
- Repeated equivalent tool calls without new evidence trigger loop handling.
- Per-run and tenant-period model spend ceilings; request reservations before paid calls.
- Bounded output tokens and evidence size; stop with a partial result when limits are exhausted.

Persist: case goal, structured evidence references, decision summaries, plan/progress, action IDs, waiting reason, consumed budget, and policy/model/prompt versions. Re-read mutable business facts before an action. Checkpoint memory is not proof that old inventory or approval remains valid. No cross-tenant memory or automatic promotion of previous generated answers into authoritative knowledge.

## 8. Feedback

An operator correction creates a feedback record referencing the case, run, evidence, and error category. The developer reviews it, adjusts code/policy/retrieval as appropriate, and adds a regression scenario. Approved corrections may become curated evidence. Feedback does not automatically rewrite rules or promote an unverified statement into retrieval.

## 9. Definition of done

### Release A

- Both workflows can be completed manually through the .NET application against the simulator.
- Ineligible, duplicate, stale, and conflicting actions are rejected or reconciled correctly.
- Deterministic outcome assertions are independent of generated text.

### Release B

- Retrieval is measured separately from generation.
- The agent can complete, clarify, escalate, or fail usefully.
- Model/tool versions and costs are recorded.
- A fixed-workflow baseline and agent are compared on the same cases and tools.

### Portfolio v1

- Tenant access tests cover browser/API, retrieval, files, run inspection, background work, and execution.
- Approval modification/expiry and concurrent-action tests pass.
- Defined crash/duplicate/uncertain-result scenarios produce no observed duplicate business actions.
- All critical deterministic invariants in evaluation.md pass; model-quality results are reported honestly, including failures and uncertainty.
- A fresh environment can start, seed, run offline smoke tests, and execute the benchmark using documented tasks.
- A backup is restored into a separate test environment and an interrupted case is reconciled.
- Documentation includes architecture, setup, operation, evaluation results, limitations, and a five-minute demo script.

Targets are prospective acceptance criteria, not achieved results. Synthetic operation demonstrates engineering behavior, not real-world adoption, causal business value, or production experience.

## 10. Sources and rationale

Verified against official documentation on 20 October 2026. Product scope and numeric budgets are design decisions, not recommendations taken from these sources.

- [.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core): .NET 10 is LTS and supported through November 2028.
- [ASP.NET integration testing](https://learn.microsoft.com/en-us/aspnet/core/test/integration-tests?view=aspnetcore-10.0): WebApplicationFactory provides the application-level test host.
- [LangGraph persistence](https://docs.langchain.com/oss/python/langgraph/persistence): persistent checkpoints support continuity; in-memory state is insufficient after restart.
- [RabbitMQ reliability](https://www.rabbitmq.com/docs/reliability): acknowledgements/confirms support reliable delivery while duplicates remain possible.
- [PostgreSQL row security](https://www.postgresql.org/docs/current/ddl-rowsecurity.html): runtime roles and ownership matter because privileged roles can bypass policies.
- [Python telemetry with Aspire](https://aspire.dev/dashboard/standalone-for-python/): a standalone dashboard can receive Python OTLP telemetry.
- [Tau-bench](https://arxiv.org/abs/2406.12045): a useful precedent for evaluating final task state rather than response plausibility alone.
