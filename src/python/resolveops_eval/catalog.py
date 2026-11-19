"""Run the frozen development catalog; preserve every result, including failed trials."""

import argparse
import hashlib
import json
import os
import re
from collections import Counter
from datetime import UTC, datetime
from pathlib import Path
from typing import Any
from uuid import uuid4

from .cli import main as run_trial
from .contracts import decode_json
from .transport import EvaluationError


def load_catalog(path: Path) -> list[str]:
    manifest = decode_json(path.read_bytes())
    if (
        set(manifest) != {"schemaVersion", "id", "split", "scenarios"}
        or type(manifest["schemaVersion"]) is not int
        or manifest["schemaVersion"] != 1
        or manifest["id"] != "phase2-development-v1"
        or manifest["split"] != "development"
        or not isinstance(manifest["scenarios"], list)
        or len(manifest["scenarios"]) != 20
    ):
        raise EvaluationError("invalid_development_catalog")
    names = manifest["scenarios"]
    if any(
        not isinstance(name, str) or not re.fullmatch(r"[a-z0-9-]{1,64}", name) for name in names
    ):
        raise EvaluationError("invalid_catalog_identity")
    if len(set(names)) != 20:
        raise EvaluationError("duplicate_catalog_identity")
    return list(names)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Twenty synthetic development source scenarios")
    parser.add_argument("--catalog", type=Path, default=Path("eval/catalog.json"))
    parser.add_argument("--report-dir", type=Path, required=True)
    args = parser.parse_args(argv)
    names = load_catalog(args.catalog)
    args.report_dir.mkdir(parents=True, exist_ok=True)
    path = args.report_dir / f"catalog-{uuid4()}.json"
    summary: dict[str, Any] = {
        "reportSchemaVersion": 1,
        "catalogId": "phase2-development-v1",
        "split": "development",
        "catalogChecksum": hashlib.sha256(args.catalog.read_bytes()).hexdigest(),
        "sourceChecksum": os.environ.get("RESOLVEOPS_SOURCE_CHECKSUM"),
        "codeRevision": os.environ.get("RESOLVEOPS_CODE_REVISION"),
        "simulatorAssemblySha256": os.environ.get("RESOLVEOPS_SIMULATOR_ASSEMBLY_SHA256"),
        "startedAt": datetime.now(UTC).isoformat(),
        "status": "running",
        "results": [],
        "variant": "scripted-manual-source-workflows",
        "model": None,
        "paidUsageCents": 0,
        "trialConcurrency": 1,
    }
    with path.open("x") as output:

        def save() -> None:
            output.seek(0)
            json.dump(summary, output, indent=2, allow_nan=False)
            output.write("\n")
            output.truncate()
            output.flush()

        save()
        try:
            for name in names:
                before = set(args.report_dir.glob("*.json"))
                code = run_trial(
                    [
                        "--scenario",
                        str(args.catalog.parent / "scenarios" / f"{name}.json"),
                        "--oracle",
                        str(args.catalog.parent / "oracles" / f"{name}.json"),
                        "--report-dir",
                        str(args.report_dir),
                    ]
                )
                created = set(args.report_dir.glob("*.json")) - before
                if len(created) != 1:
                    raise EvaluationError("trial_report_identity_missing")
                report_path = created.pop()
                raw = report_path.read_bytes()
                report = json.loads(raw)
                summary["results"].append(
                    {
                        "scenarioId": name,
                        "status": report["status"],
                        "exitCode": code,
                        "runId": report["runId"],
                        "reportFile": report_path.name,
                        "reportSha256": hashlib.sha256(raw).hexdigest(),
                        "scenarioChecksum": report.get("scenarioChecksum"),
                        "oracleChecksum": report.get("oracleChecksum"),
                        "matchedOutcome": report.get("verdict", {}).get("matched_outcome"),
                        "failures": report.get("verdict", {}).get("failures", []),
                        "error": report.get("error"),
                        "sourceCommandConcurrency": report.get("sourceCommandConcurrency", 1),
                    }
                )
                save()
            counts = Counter(result["status"] for result in summary["results"])
            summary["counts"] = {name: counts[name] for name in ("passed", "failed", "error")}
            summary["status"] = "passed" if counts["passed"] == 20 else "failed"
        except (OSError, ValueError, KeyError, TypeError, EvaluationError):
            summary["status"] = "error"
            summary["error"] = "catalog_execution_incomplete"
        finally:
            summary["finishedAt"] = datetime.now(UTC).isoformat()
            save()
    print(
        json.dumps(
            {"status": summary["status"], "report": str(path), "counts": summary.get("counts")}
        )
    )
    return 0 if summary["status"] == "passed" else 1


if __name__ == "__main__":
    raise SystemExit(main())
