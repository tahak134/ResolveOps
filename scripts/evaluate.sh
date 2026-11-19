#!/usr/bin/env bash
# Local synthetic evaluation only. No normal source database reset or application mutations.
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p .artifacts/evaluation .cache/dotnet .cache/nuget
exec 9>.artifacts/evaluation.lock
flock -n 9 || { echo 'Another evaluation run holds the local lock.' >&2; exit 2; }
compose=(docker compose -f compose.yaml -f compose.evaluation.yaml --profile evaluation)
if [[ -n "$("${compose[@]}" ps -a -q evaluation-source)" ]]; then
    echo 'evaluation-source already exists; inspect it before starting another run.' >&2
    exit 2
fi
export RESOLVEOPS_UID="$(id -u)" RESOLVEOPS_GID="$(id -g)"
export RESOLVEOPS_EVAL_SCHEMA="eval_$(python3 -c 'import uuid; print(uuid.uuid4().hex)')"
export RESOLVEOPS_EVALUATOR_KEY="$(python3 -c 'import secrets; print(secrets.token_hex(32))')"
export RESOLVEOPS_EVENT_SIGNING_KEY="$(python3 -c 'import secrets; print(secrets.token_hex(32))')"
export RESOLVEOPS_CODE_REVISION="$(git rev-parse HEAD)"
source_checksum() {
    git ls-files -co --exclude-standard -z -- src tests infra scripts eval .config \
        compose.yaml compose.evaluation.yaml Directory.Build.props global.json ResolveOps.slnx \
        .editorconfig pyproject.toml uv.lock | LC_ALL=C sort -zu | xargs -0 sha256sum | sha256sum | cut -d ' ' -f 1
}
export RESOLVEOPS_SOURCE_CHECKSUM="$(source_checksum)"
cleanup() {
    "${compose[@]}" rm --stop --force evaluation-source >/dev/null
}
trap cleanup EXIT
"${compose[@]}" run --rm --no-deps tools dotnet build ResolveOps.slnx -p:RestoreLockedMode=true -warnaserror
export RESOLVEOPS_SIMULATOR_ASSEMBLY_SHA256="$(sha256sum src/dotnet/ResolveOps.Simulator/bin/Debug/net10.0/ResolveOps.Simulator.dll | cut -d ' ' -f 1)"
if [[ "$(source_checksum)" != "$RESOLVEOPS_SOURCE_CHECKSUM" ]]; then
    echo 'Evaluation inputs changed during build; rerun against a stable checkout.' >&2
    exit 2
fi
"${compose[@]}" exec -T postgres psql -U resolveops -d resolveops_sim_tests -v ON_ERROR_STOP=1 \
    -c "CREATE SCHEMA \"$RESOLVEOPS_EVAL_SCHEMA\";"
if ! "${compose[@]}" up -d --no-deps --wait --wait-timeout 180 evaluation-source; then
    "${compose[@]}" logs --no-color --tail 80 evaluation-source >&2
    exit 2
fi
if [[ "${1:-}" == "--checks" ]]; then
    "${compose[@]}" run --rm --no-deps evaluator-checks
elif [[ "${1:-}" == "--catalog" ]]; then
    "${compose[@]}" run --rm --no-deps evaluator python -m resolveops_eval.catalog --report-dir /reports
elif [[ $# -eq 0 ]]; then
    "${compose[@]}" run --rm --no-deps evaluator
else
    "${compose[@]}" run --rm --no-deps evaluator "$@"
fi
