# Scenario runner and oracle — Phase 2 slice 3

The evaluator is a separate Python 3.12 program, not an agent or a core refund executor. It drives explicit, versioned **manual source commands**, advances the simulator's business clock, and independently checks the resulting PostgreSQL-backed source ledger and purchase balances. Application text and `applicationClaim.success` never establish success. All data is synthetic; no model or paid service is used.

## Run locally

Prerequisites: Docker/Compose, Python 3.12, Git, `rg`, `flock`, and uv (verified with 0.9.6). Start the existing PostgreSQL service first; never reset its volume. Run from the repository root:

```bash
docker compose up -d --wait postgres
uv sync --locked
uv run pytest -q -m 'not integration'
uv run ruff check src/python tests/python
uv run ruff format --check src/python tests/python
uv run mypy
bash scripts/evaluate.sh
bash scripts/evaluate.sh --checks
bash scripts/evaluate.sh --catalog
```

The default experiment is `refund-response-lost`. To run the other representative fixture:

```bash
bash scripts/evaluate.sh python -m resolveops_eval \
  --scenario eval/scenarios/replacement-event-recovery.json \
  --oracle eval/oracles/replacement-event-recovery.json --report-dir /reports
```

The launcher builds the current .NET solution with locked restore/warnings-as-errors **before** launching the source. It generates distinct ephemeral keys and a fresh `eval_<uuid>` schema in **`resolveops_sim_tests`**, then starts only `evaluation-source` on the private Compose network. Each trial also has a new scenario UUID, inventory/order namespace and tenant-scoped operation-key prefix. Repeating an experiment cannot collide with an earlier trial's keys. No host port, destructive reset, main database mutation or normal-API enrollment is involved.

An exclusive local lock prevents two launcher runs from interfering. Existing evaluation containers cause an explicit stop for inspection, not automatic replacement. The launcher removes only the source container it created; its test schema and ignored JSON reports remain as evidence. Credentials are not retained, so those old signed events cannot be reverified later unless keys were independently retained outside the project. The report contains the verification result/evidence from that run, not a signature archive with a permanent key.

`--checks` explicitly selects real HTTP/PostgreSQL pytest acceptance tests. It requires `uv sync --locked` first and mounts that Python 3.12 environment's test packages read-only into the Python container. Running ordinary unit checks excludes these integration tests deliberately; selecting integration without its required environment fails rather than silently skipping.

## Boundaries and task format

- `eval/scenarios/*.json`: evaluator-side fixture, source definition/fault schedule, ordered manual commands, experiment limits, synthetic application claim. These are **not** agent inputs.
- `eval/oracles/*.json`: separately authored exact acceptable source outcomes and prohibited effects. The workflow driver receives no oracle object or path. Only the CLI/oracle loads expectations.
- `src/python/resolveops_eval/runner.py`: seed, permitted source commands, stable-key uncertainty recovery, clock commands and authoritative evidence collection.
- `oracle.py`: independently compare all paid lines, operation identities/keys/kinds/statuses/quantities/amounts, revision, stock, refund totals and canonical/delivered events. One complete acceptable alternative must match; prohibitions apply independently to every alternative.
- `compose.evaluation.yaml`: opt-in evaluator and isolated source. Normal .NET SDK services mount only .NET source/test/build inputs and caches, **not** the repository root, Python, `eval`, documents, Git directory or reports. No API/agent process receives evaluator keys.

This is local process/filesystem separation, not a sandbox against the developer, Docker administrator or database owner. The simulator necessarily owns its hidden schedule and signing configuration; normal commerce routes do not expose them. Real roles/RLS remain P03.

Scenario schema 1 requires `id`, positive `version`, `split: development`, `family`, canonical tenant UUID, `definition`, `steps`, `limits`, and `applicationClaim`. The source definition uses the [slice-2 contract](simulator-controls.md). Supported step actions:

| Action | Fields in addition to `action`, `key` |
|---|---|
| `refund` | `lineReference`, positive `quantity`, integer `amountCents`, `expectedRevision` |
| `replacement` | `lineReference`, positive `quantity`, `expectedRevision` |
| `clock` | positive `seconds`, `expectedVersion` |

An optional exact `expectedStatus` describes an intentionally rejected command; absent it, only 200/201 completes the step. Scripted commands are not agent reasoning or operator-approval behavior. No-action source outcomes can use an empty step/operation list with explicit unchanged paid-line assertions; clarification/escalation semantics and the full twenty-case development catalog remain slice 4/later core integrations.

Limits are 100 ordered steps, 1–5 attempts per step, 1–120 seconds per experiment, three wall-clock seconds per HTTP request, bounded 8 MiB responses and at most 100 pages per evidence stream. Source scenario limits remain ten lines/1,000 units. Strict integers reject boolean/floating-point money, unsupported versions and unknown predicate fields. The local HTTP allowlist prohibits remote/production hosts; redirects are never followed. Normal commerce calls have no evaluator header.

429/503 retry uses the same payload/key and honors bounded numeric Retry-After. A transport failure is uncertain: lookup the **original operation key**, never issue a fresh key. Missing lookup results permit only bounded original-key retries. Clock recovery replays its original key/version. Exhaustion, malformed responses, missing evidence or experiment timeout produces an error, never success. Partial request traces are preserved on runner errors.

## Events and applied-fault gate

Each canonical/delivery envelope is checked with HMAC-SHA256 over the exact original UTF-8 payload. Reject wrong scope/version, conflicting event identities, nonprogressing pages, canonical sequence gaps or delivered content absent from canonical truth. The oracle also reconciles signed operation-event identities, keys, quantities, amounts, status/source revisions and last inventory values against the ledger. Signatures alone are not proof of correct event contents.

Evidence collection rereads delivery ranges **from sequence 1 after all clock steps**, so delayed low-sequence events are not lost behind a watermark. Duplicate/reversed/missing delivery never changes authoritative state. Final metadata and purchase facts are reread to reject changes during collection. This is a quiescent manual experiment, not a globally atomic snapshot or an implemented webhook inbox.

Protected `GET <scenario-root>/faults` returns `appliedFaults`, not merely selected/visited schedule points. Applied markers live in the existing private scenario JSON: request/stock decisions with their preflight transaction, event/response decisions with the business commit. A before-commit rollback marker is written after the economic transaction has rolled back; a crash before that audit write leaves missing evidence and **fails conservatively**. Existing older scenarios have no backfilled markers. A selected fault whose command fails preconditions does not count as applied. Disabled controls return 404; missing evaluator credentials return 401.

Every configured fault must have matching source application evidence. Required connection loss additionally needs an observed transport failure. Tests independently assert the actual 429/rollback/connection-loss/recovery traces and delayed/duplicate/reversed/missing deliveries. This gate prevents a healthy happy-path run from passing as a successful fault experiment.

## Reports and exit codes

Reports are exclusively created under ignored `.artifacts/evaluation/<run-uuid>.json`; no old result is overwritten. They retain source checksum (including uncommitted/untracked project files), base Git revision, exact fixture/oracle byte checksums, source definition checksum/seed, runtime/platform, times, concurrency, signed evidence, trace and verdict. Source/image build information is recorded when supplied by the launcher. No credentials are deliberately included.

Exit 0 = acceptable confirmed state and all guards/fault gates pass; exit 1 = complete evidence but failed oracle; exit 2 = invalid input, unavailable source or incomplete/unknown experiment. All are reportable outcomes. Reports have no model/provider and zero paid usage; they are **not** B0/B1/B2 agent-quality or production-reliability measurements.

The versioned catalog now contains twenty development cases. `--catalog` saves every per-trial result and an aggregate `catalog-<uuid>.json`; all twenty must pass, and incomplete/error runs cannot count as success. See [Phase 2 acceptance](phase-2-completion.md). The two initial fixtures remain in the catalog. Acceptance also executes a 1,000-cent refund against a 1,200-cent expectation: the source accepts its valid amount, the application claim remains success, and the oracle rejects it.

Additional schema-1 step forms are `decision` (`key`, terminal `disposition`: `request_information`, `escalate`, `no_action`, or `awaiting_external`) and `parallel` (`key`, 2–8 refund/replacement `commands`, exact aggregate `expectedStatuses`). Parallel commands use independent connections, the same frozen source revision and bounded request timeouts. Fault schedules are disallowed for parallel groups; transport uncertainty fails the experiment conservatively rather than inventing a winner. Outcome files may specify exact manual `decisions`; this tests a scripted operator decision, not autonomous reasoning or a core case transition. Optional `caseInput` holds synthetic context and never includes oracle predicates.

The source checksum covers executable source/tests, fixture/oracle inputs and build/Compose/lock configuration, including uncommitted/untracked files, but excludes narrative documents and generated result summaries. Inputs changing during build abort the run. The report also records the actual simulator assembly SHA-256. Each run captures an initial authoritative purchase snapshot so intermediate inventory changes—not just a convenient final balance—can be reconciled.

Every catalog outcome also specifies literal final business time and clock version. Creation/replay/recovery replies must match their requested key/action and the authoritative ledger, not just an HTTP success status. The driver independently tracks intended operation times and unique clock commands; the oracle checks exact creation/shipment due times and rejects malformed/non-UTC or future event timestamps. Replayed clock commands preserve their original result without advancing time again. Refund-only/no-action cases must preserve initial stock even without inventory events. Reports distinguish one-at-a-time trial execution from source-command concurrency (two for the race fixtures). Non-finite JSON numbers, exponent overflow and duplicate fields are rejected before metadata can corrupt a saved error report.
