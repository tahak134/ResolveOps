import json
from pathlib import Path

from resolveops_eval.oracle import assess
from resolveops_eval.runner import validate_scenario
from test_oracle import example


def test_manual_waiting_decision_is_checked_separately_from_success_claims():
    expected, actual = example()
    outcome = expected["acceptableOutcomes"][0]
    outcome.update(
        revision=1,
        operations=[],
        canonicalCounts={},
        deliveredCounts={},
        decisions=["request_information"],
    )
    outcome["lines"][0].update(refundedQuantity=0, refundedCents=0, remainingRefundableCents=7000)
    actual["purchase"]["lines"][0].update(
        refundedQuantity=0, refundedCents=0, remainingRefundableCents=7000
    )
    actual["purchase"]["revision"] = 1
    actual["ledger"].update(count=0, refundedCents=0, operations=[])
    actual["canonicalEvents"] = actual["deliveredEvents"] = []
    actual["trace"] = []
    actual["manualDecisions"] = ["request_information"]
    assert assess(expected, actual).passed
    actual["manualDecisions"] = ["no_action"]
    assert not assess(expected, actual).passed


def test_bounded_parallel_mutations_are_an_explicit_supported_task():
    scenario = json.loads(Path("eval/scenarios/refund-response-lost.json").read_text())
    scenario["definition"]["faults"] = []
    command = scenario["steps"][0]
    scenario["steps"] = [
        {
            "action": "parallel",
            "key": "race",
            "commands": [command, dict(command, key="second")],
            "expectedStatuses": [201, 409],
        }
    ]
    validate_scenario(scenario)
