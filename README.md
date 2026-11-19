# ResolveOps — Multi-Tenant Customer Operations Agent

ResolveOps is an independently developed customer-operations application that investigates cases, retrieves relevant policies, proposes a resolution, and executes permitted actions through a transactional business backend.

The project combines **C#/.NET for business workflows and action safeguards** with **Python for retrieval, agent execution, machine learning, and evaluation**.

## Status

Phase 1 implements PostgreSQL-backed cases/messages, version-checked intake commands, paginated audit history, a separate stateful commerce simulator, and manually triggered original-SKU replacements with canonical proposals, development approvals, a durable action ledger, and source-status reconciliation. The final acceptance suite has 74 passing tests; see the [completion record](docs/phase-1-completion.md) and [repeatable demo](docs/phase-1-demo.md). Authentication and the Python agent remain planned. Agent behavior and reliability measurements will be published when implemented and evaluated.

See [local development](docs/development.md) for executable startup and test commands, and [implementation status](docs/implementation-status.md) for the distinction between completed and planned work.

Phase 2 adds [multi-line source accounting](docs/simulator-accounting.md), [protected fault/clock/event controls](docs/simulator-controls.md), and a separate [Python scenario runner and oracle](docs/scenario-runner.md). Its twenty synthetic development scenarios cover both remedies, multi-line/prior-partial accounting, replay/conflict, uncertainty, no-action decisions and concurrent races. Run `bash scripts/evaluate.sh --catalog` for per-trial and aggregate JSON evidence. See the [Phase 2 acceptance record](docs/phase-2-completion.md) for measured gates and limitations. This does not add a core refund workflow or Python agent.

## Supported scope

The first release targets two workflows:

- **Damaged-item replacement:** investigate an order, check policy and stock, obtain required consent or approval, and verify replacement dispatch.
- **Refund exceptions:** establish the remaining refundable amount, obtain required approval, and reconcile uncertain provider responses without issuing a duplicate refund.

A stateful commerce simulator supplies synthetic orders, inventory, shipments, and refund records. It enables independent testing of failures such as a successful refund whose HTTP response is lost.

## Planned architecture

```mermaid
flowchart TD
    UI[React operator console] --> API[ASP.NET Core business API]
    API --> Core[(Business records)]
    API --> Worker[.NET action worker]
    Worker --> Simulator[Stateful commerce simulator]
    Worker --> Queue[RabbitMQ]
    Queue --> Agent[Python / LangGraph agent]
    Agent -->|Scoped tools and proposals| API
    Agent --> Retrieval[Policy retrieval]
    Retrieval --> AI[(PostgreSQL / pgvector)]
    Agent --> Checkpoints[(Persistent execution state)]
    Evaluator[Independent evaluation runner] --> API
    Evaluator --> Simulator
```

The agent may request an action. The .NET application authorizes it against current business state, policy, consent, approval, and previous attempts. The simulator owns the authoritative commerce ledger; model-generated text does not establish successful completion.

## Technology choices

| Area | Stack |
|---|---|
| Business backend | C#, .NET 10, ASP.NET Core, EF Core, Npgsql |
| AI runtime | Python 3.12, FastAPI, Pydantic, LangGraph |
| Data and retrieval | PostgreSQL, pgvector, PostgreSQL full-text search |
| Messaging | RabbitMQ, introduced after the first working slice |
| Operator console | React, TypeScript, Vite |
| Observability | OpenTelemetry and Aspire dashboard |
| Verification | xUnit, pytest, Testcontainers, Playwright |
| Local environment | Docker Compose |

The .NET/PostgreSQL manual replacement slice is executable locally. Both APIs refuse to start outside Development/Testing; this is not a production-authenticated application. Other stack components remain planned until their corresponding milestone.

## Documentation

Read the implementation package in this order:

1. [Product specification](docs/spec.md) — scope, workflows, user stories, constraints, and release criteria.
2. [Architecture and contracts](docs/architecture.md) — runtime topology, ownership, data model, APIs, events, action safety, recovery, and deployment.
3. [Implementation plan](docs/implementation-plan.md) — ten phases, 34 work packages, dependencies, estimates, and the first-week checklist.
4. [Evaluation and scenario catalog](docs/evaluation.md) — baselines, dataset splits, metrics, fault injection, and 32 critical scenarios.

## Implementation milestones

| Release | Outcome |
|---|---|
| A | Deterministic .NET business application, simulator, manual workflows, identity, and tenancy |
| B | Versioned policy retrieval and a bounded Python agent, compared against simpler baselines |
| Portfolio v1 | Persistent execution, approvals, recovery, budgets, observability, and reproducible evaluation |

## Evaluation approach

Tests verify final commerce state, required approvals, permitted quantities and amounts, and the absence of duplicate or unauthorized actions. Retrieval and agent quality are measured separately. Evaluation results will include failed runs, actual model usage, configuration versions, and benchmark limitations.

All initial business data and scenarios are synthetic. Simulated operators and local load tests will not be represented as real customer adoption or production traffic.
