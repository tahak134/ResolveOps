"""Persist complete local experiment reports, including failure/unknown outcomes."""

import argparse
import hashlib
import json
import os
import platform
import re
import sys
from dataclasses import asdict
from datetime import UTC, datetime
from pathlib import Path
from typing import Any
from uuid import uuid4

from .contracts import decode_json
from .oracle import assess, validate_expectation
from .runner import run_scenario, validate_scenario
from .transport import EvaluationError, SourceClient


def _load(path: Path) -> tuple[dict[str, Any], str]:
    with path.open("rb") as source:
        raw = source.read(1024 * 1024 + 1)
    if len(raw) > 1024 * 1024:
        raise EvaluationError("experiment_file_too_large")
    value = decode_json(raw)
    if not isinstance(value, dict):
        raise EvaluationError("experiment_file_must_be_object")
    return value, hashlib.sha256(raw).hexdigest()


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Local deterministic source evaluator (no agent)")
    parser.add_argument("--scenario", type=Path, required=True)
    parser.add_argument("--oracle", type=Path, required=True)
    parser.add_argument("--report-dir", type=Path, required=True)
    args = parser.parse_args(argv)
    run_id = uuid4()
    args.report_dir.mkdir(parents=True, exist_ok=True)
    report_path = args.report_dir / f"{run_id}.json"
    report: dict[str, Any] = {
        "reportSchemaVersion": 1,
        "runId": str(run_id),
        "status": "error",
        "startedAt": datetime.now(UTC).isoformat(),
        "variant": "manual-source-workflow",
        "model": None,
        "paidUsageCents": 0,
        "concurrency": 1,
        "pythonVersion": platform.python_version(),
        "platform": platform.platform(),
        "codeRevision": os.environ.get("RESOLVEOPS_CODE_REVISION") or None,
        "simulatorAssemblySha256": os.environ.get("RESOLVEOPS_SIMULATOR_ASSEMBLY_SHA256") or None,
    }
    exit_code = 2
    # Exclusive output: never overwrite evidence from an earlier execution.
    with report_path.open("x") as output:
        try:
            checksum = os.environ.get("RESOLVEOPS_SOURCE_CHECKSUM", "")
            if not re.fullmatch(r"[a-fA-F0-9]{64}", checksum):
                raise EvaluationError("source_checksum_required")
            report["sourceChecksum"] = checksum
            scenario, scenario_checksum = _load(args.scenario)
            expected, oracle_checksum = _load(args.oracle)
            validate_scenario(scenario)
            report.update(
                {
                    "scenarioId": scenario.get("id"),
                    "scenarioVersion": scenario.get("version"),
                    "scenarioChecksum": scenario_checksum,
                    "oracleChecksum": oracle_checksum,
                    "split": scenario.get("split"),
                    "family": scenario.get("family"),
                    "seed": scenario.get("definition", {}).get("seed"),
                    "trialConcurrency": 1,
                    "sourceCommandConcurrency": max(
                        [
                            len(step["commands"]) if step["action"] == "parallel" else 1
                            for step in scenario["steps"]
                        ]
                        or [1]
                    ),
                }
            )
            validate_scenario(scenario)
            if (
                expected.get("schemaVersion") != 1
                or expected.get("scenarioId") != scenario["id"]
                or expected.get("scenarioVersion") != scenario["version"]
            ):
                raise EvaluationError("oracle_identity_mismatch")
            validate_expectation(expected)
            key = os.environ.get("RESOLVEOPS_EVALUATOR_KEY", "")
            signing = os.environ.get("RESOLVEOPS_EVENT_SIGNING_KEY", "")
            if min(len(key.encode()), len(signing.encode())) < 32 or key == signing:
                raise EvaluationError("distinct_evaluator_credentials_required")
            client = SourceClient(os.environ.get("RESOLVEOPS_EVALUATION_URL", ""), key, 3)
            observed = run_scenario(scenario, client, signing, run_id)
            report["observed"] = observed
            verdict = assess(expected, observed)
            report["verdict"] = asdict(verdict)
            report["status"] = "passed" if verdict.passed else "failed"
            exit_code = 0 if verdict.passed else 1
        except EvaluationError as exc:
            report["error"] = str(exc)
            if exc.evidence is not None:
                report["partialEvidence"] = exc.evidence
        except (OSError, ValueError, KeyError, TypeError, AttributeError) as exc:
            # File paths, HTTP bodies, and exception text can contain secrets: do not echo them.
            report["error"] = "invalid_input_or_source_contract"
            report["errorClass"] = type(exc).__name__
        finally:
            report["finishedAt"] = datetime.now(UTC).isoformat()
            json.dump(report, output, indent=2, allow_nan=False)
            output.write("\n")
    print(
        json.dumps({"status": report["status"], "runId": str(run_id), "report": str(report_path)})
    )
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
