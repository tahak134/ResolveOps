import json
from pathlib import Path

from resolveops_eval.catalog import load_catalog
from resolveops_eval.oracle import validate_expectation
from resolveops_eval.runner import validate_scenario


def test_catalog_has_twenty_distinct_versioned_development_cases_and_separate_oracles():
    root = Path("eval")
    names = load_catalog(root / "catalog.json")
    assert len(names) == len(set(names)) == 20
    for name in names:
        scenario = json.loads((root / "scenarios" / f"{name}.json").read_text())
        expected = json.loads((root / "oracles" / f"{name}.json").read_text())
        assert scenario["id"] == expected["scenarioId"] == name
        assert scenario["version"] == expected["scenarioVersion"] == 1
        assert scenario["split"] == "development"
        assert "acceptableOutcomes" not in scenario
        assert all(
            "businessTime" in outcome and "clockVersion" in outcome
            for outcome in expected["acceptableOutcomes"]
        )
        validate_scenario(scenario)
        validate_expectation(expected)
