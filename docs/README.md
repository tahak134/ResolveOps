# ResolveOps documentation

Read these documents in order:

1. [Product specification](spec.md): scope, workflows, user stories, constraints, and release criteria.
2. [Architecture and contracts](architecture.md): .NET/Python ownership, data model, APIs, events, recovery, and deployment.
3. [Implementation plan](implementation-plan.md): ordered phases, work packages, dependencies, estimates, and first-week tasks.
4. [Evaluation and scenario catalog](evaluation.md): baselines, dataset splits, metrics, fault injection, and release gates.

These documents describe the intended implementation. Completed features and measured results are tracked separately from planned capabilities.

For executable local work, see [development setup](development.md), the [manual replacement walkthrough](manual-replacement.md), and [implementation status](implementation-status.md).

See [case messages and intake commands](case-interactions.md) for interaction APIs and cursor paging, the [Phase 1 demo](phase-1-demo.md) for the repeatable acceptance/seed commands, and the [Phase 1 completion record](phase-1-completion.md) for evidence against the original exit criteria.

Phase 2 is divided into [four slices](phase-2-slices.md). See [simulator accounting](simulator-accounting.md), [simulator controls](simulator-controls.md), the [Python runner/oracle and catalog runbook](scenario-runner.md), and the [Phase 2 acceptance record](phase-2-completion.md). The four original planning documents remain unchanged.
