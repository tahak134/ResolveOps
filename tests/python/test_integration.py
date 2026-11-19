"""Real HTTP + PostgreSQL acceptance; explicitly selected, never silently skipped."""

import json
import os
from copy import deepcopy
from pathlib import Path
from uuid import uuid4

import pytest
from resolveops_eval.cli import main
from resolveops_eval.oracle import assess
from resolveops_eval.runner import run_scenario
from resolveops_eval.transport import SourceClient

ROOT = Path(os.environ.get("RESOLVEOPS_EVAL_FIXTURES", "eval"))


@pytest.mark.integration
def test_real_response_loss_recovers_once_and_wrong_refund_is_not_success(tmp_path):
    scenario = json.loads((ROOT / "scenarios/refund-response-lost.json").read_text())
    expected = json.loads((ROOT / "oracles/refund-response-lost.json").read_text())
    key, signing = (
        os.environ["RESOLVEOPS_EVALUATOR_KEY"],
        os.environ["RESOLVEOPS_EVENT_SIGNING_KEY"],
    )
    client = SourceClient(os.environ["RESOLVEOPS_EVALUATION_URL"], key, 3)
    observed = run_scenario(scenario, client, signing, uuid4())
    assert assess(expected, observed).passed
    assert observed["ledger"]["count"] == 1
    assert any(row["result"] == "transport_uncertain" for row in observed["trace"])
    assert any(row["result"] == "recovered_original_key" for row in observed["trace"])
    wrong = deepcopy(scenario)
    wrong["steps"][0]["amountCents"] = 1000
    wrong_path = tmp_path / "wrong-refund.json"
    wrong_path.write_text(json.dumps(wrong))
    reports = Path(os.environ.get("RESOLVEOPS_EVAL_REPORTS", str(tmp_path / "reports")))
    before = set(reports.glob("*.json"))
    assert (
        main(
            [
                "--scenario",
                str(wrong_path),
                "--oracle",
                str(ROOT / "oracles/refund-response-lost.json"),
                "--report-dir",
                str(reports),
            ]
        )
        == 1
    )
    report = json.loads((set(reports.glob("*.json")) - before).pop().read_text())
    assert report["status"] == "failed"
    wrong_observed = report["observed"]
    assert wrong_observed["applicationClaim"]["success"] is True
    assert wrong_observed["ledger"]["refundedCents"] == 1000
    assert not assess(expected, wrong_observed).passed


@pytest.mark.integration
def test_real_replacement_retries_and_reads_delayed_reversed_duplicate_events():
    scenario = json.loads((ROOT / "scenarios/replacement-event-recovery.json").read_text())
    expected = json.loads((ROOT / "oracles/replacement-event-recovery.json").read_text())
    client = SourceClient(
        os.environ["RESOLVEOPS_EVALUATION_URL"], os.environ["RESOLVEOPS_EVALUATOR_KEY"], 3
    )
    observed = run_scenario(scenario, client, os.environ["RESOLVEOPS_EVENT_SIGNING_KEY"], uuid4())
    assert assess(expected, observed).passed
    assert [x["sequence"] for x in observed["deliveredEvents"]] == [3, 1, 1]
    assert [x["status"] for x in observed["trace"] if x["result"] == "http"][:2] == [429, 503]
    assert any(row["result"] == "transport_uncertain" for row in observed["trace"])
    assert observed["metadata"]["clockVersion"] == 3
