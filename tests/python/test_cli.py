import json
from pathlib import Path

import pytest
from resolveops_eval.cli import main


def test_cli_rejects_mismatched_oracle_before_any_source_access(tmp_path, monkeypatch):
    scenario = json.loads(Path("eval/scenarios/refund-response-lost.json").read_text())
    oracle = json.loads(Path("eval/oracles/refund-response-lost.json").read_text())
    oracle["scenarioVersion"] = 2
    scenario_path, oracle_path = tmp_path / "scenario.json", tmp_path / "oracle.json"
    scenario_path.write_text(json.dumps(scenario))
    oracle_path.write_text(json.dumps(oracle))
    monkeypatch.setenv("RESOLVEOPS_SOURCE_CHECKSUM", "a" * 64)
    monkeypatch.setenv("RESOLVEOPS_EVALUATOR_KEY", "test-credential-not-a-checksum-123456")
    monkeypatch.setenv("RESOLVEOPS_EVENT_SIGNING_KEY", "test-signing-not-a-checksum-12345678")
    result = main(
        [
            "--scenario",
            str(scenario_path),
            "--oracle",
            str(oracle_path),
            "--report-dir",
            str(tmp_path / "reports"),
        ]
    )
    assert result == 2
    report = json.loads(next((tmp_path / "reports").glob("*.json")).read_text())
    assert report["status"] == "error"
    assert report["error"] == "oracle_identity_mismatch"
    assert "test-credential-not-a-checksum-123456" not in json.dumps(report)


@pytest.mark.parametrize("bad", ["NaN", "Infinity", "1e999"])
def test_nonfinite_input_still_saves_a_valid_error_report(tmp_path, monkeypatch, bad):
    scenario = (
        Path("eval/scenarios/refund-response-lost.json")
        .read_text()
        .replace('"seed": 104', '"seed": ' + bad)
    )
    file = tmp_path / "scenario.json"
    file.write_text(scenario)
    monkeypatch.setenv("RESOLVEOPS_SOURCE_CHECKSUM", "a" * 64)
    assert (
        main(
            [
                "--scenario",
                str(file),
                "--oracle",
                "eval/oracles/refund-response-lost.json",
                "--report-dir",
                str(tmp_path / "reports"),
            ]
        )
        == 2
    )
    report = json.loads(next((tmp_path / "reports").glob("*.json")).read_text())
    assert report["status"] == "error"
