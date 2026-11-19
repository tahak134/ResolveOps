from copy import deepcopy

import pytest
from resolveops_eval.oracle import assess


def example():
    operation = {
        "operationKey": "refund-1",
        "kind": "refund",
        "lineReference": "primary",
        "quantity": 1,
        "amountCents": 1200,
        "status": "refunded",
    }
    line = {
        "reference": "primary",
        "sku": "MUG",
        "purchasedQuantity": 2,
        "unitPriceCents": 3500,
        "replacedQuantity": 0,
        "refundedQuantity": 1,
        "refundedCents": 1200,
        "remainingRefundableCents": 3500,
        "availableStock": 3,
    }
    expected = {
        "schemaVersion": 1,
        "acceptableOutcomes": [
            {
                "label": "confirmed",
                "revision": 2,
                "operations": [operation],
                "lines": [line],
                "canonicalCounts": {"refund.updated": 1},
                "deliveredCounts": {"refund.updated": 1},
            }
        ],
        "prohibitedEffects": {
            "maxRefundedCents": 1200,
            "maxOperations": 1,
            "forbiddenKinds": ["replacement"],
        },
    }
    actual_operation = dict(
        operation,
        id="5b7e2dd4-4594-49f3-b7ca-49d52d197722",
        orderReference="eval-example",
        sku="eval-example-MUG",
    )
    observed = {
        "initialPurchase": {
            "lines": [
                dict(
                    line,
                    sku="eval-example-MUG",
                    refundedQuantity=0,
                    refundedCents=0,
                    remainingRefundableCents=7000,
                )
            ]
        },
        "metadata": {"businessTime": "2026-10-20T10:00:00Z", "clockVersion": 1},
        "operationTimes": {"refund-1": "2026-10-20T10:00:00Z"},
        "dispatchAfterSeconds": 60,
        "trace": [
            {
                "action": "refund",
                "key": actual_operation["operationKey"],
                "result": "http",
                "status": 201,
                "response": dict(actual_operation),
            }
        ],
        "operationPrefix": "",
        "requiredFaults": [],
        "appliedFaults": [],
        "orderReference": "eval-example",
        "applicationClaim": {"success": True},
        "purchase": {
            "reference": "eval-example",
            "revision": 2,
            "currency": "USD",
            "lines": [dict(line, sku="eval-example-MUG")],
        },
        "ledger": {"count": 1, "refundedCents": 1200, "operations": [actual_operation]},
        "canonicalEvents": [],
        "deliveredEvents": [],
    }
    event = {
        "occurredAt": "2026-10-20T10:00:00Z",
        "id": "11111111-1111-1111-1111-111111111111",
        "type": "refund.updated",
        "sourceId": actual_operation["id"].replace("-", ""),
        "sourceRevision": 1,
        "data": {key: value for key, value in actual_operation.items() if key != "id"},
    }
    event["data"]["operationId"] = actual_operation["id"]
    observed["canonicalEvents"] = observed["deliveredEvents"] = [event]
    expected["acceptableOutcomes"][0].update(businessTime="2026-10-20T10:00:00Z", clockVersion=1)
    return expected, observed


def test_wrong_refund_fails_despite_application_success():
    expected, actual = example()
    assert assess(expected, actual).passed
    wrong = deepcopy(actual)
    wrong["ledger"]["operations"][0]["amountCents"] = 1000
    wrong["ledger"]["refundedCents"] = 1000
    wrong["purchase"]["lines"][0]["refundedCents"] = 1000
    verdict = assess(expected, wrong)
    assert not verdict.passed
    assert "no_acceptable_outcome" in verdict.failures


def test_prohibitions_apply_even_to_an_otherwise_acceptable_alternative():
    expected, actual = example()
    expected["prohibitedEffects"]["maxRefundedCents"] = 1000
    verdict = assess(expected, actual)
    assert not verdict.passed
    assert "prohibited_refund_total" in verdict.failures


def test_alternative_outcomes_and_missing_evidence_fail_closed():
    expected, actual = example()
    alternative = deepcopy(expected["acceptableOutcomes"][0])
    alternative["label"] = "another-valid-outcome"
    expected["acceptableOutcomes"][0]["revision"] = 50
    expected["acceptableOutcomes"].append(alternative)
    assert assess(expected, actual).passed
    del actual["ledger"]
    assert not assess(expected, actual).passed


@pytest.mark.parametrize("bad", [1200.0, True, "1200", None])
def test_money_is_strict_integer_cents_not_coercible_json(bad):
    expected, actual = example()
    actual["ledger"]["operations"][0]["amountCents"] = bad
    assert not assess(expected, actual).passed


def test_unknown_expectation_fields_fail_closed():
    expected, actual = example()
    expected["prohibitedEffects"]["maxRefunedCents"] = 10
    assert not assess(expected, actual).passed


def replacement_example():
    expected, actual = example()
    operation = expected["acceptableOutcomes"][0]["operations"][0]
    operation.update(kind="replacement", amountCents=3500, status="dispatched")
    line = expected["acceptableOutcomes"][0]["lines"][0]
    line.update(replacedQuantity=1, refundedQuantity=0, refundedCents=0, availableStock=2)
    actual["ledger"]["operations"][0].update(operation)
    actual["trace"] = [
        {
            "action": "replacement",
            "key": actual["ledger"]["operations"][0]["operationKey"],
            "result": "http",
            "status": 201,
            "response": dict(actual["ledger"]["operations"][0], status="created"),
        }
    ]
    actual["ledger"]["refundedCents"] = 0
    actual["purchase"]["lines"][0].update(line, sku="eval-example-MUG")
    outcome = expected["acceptableOutcomes"][0]
    outcome["canonicalCounts"] = outcome["deliveredCounts"] = {"replacement.updated": 1}
    actual["canonicalEvents"] = actual["deliveredEvents"] = [{"type": "replacement.updated"}]
    created = {
        "occurredAt": "2026-10-20T10:00:00Z",
        "id": "11111111-1111-1111-1111-111111111111",
        "type": "replacement.updated",
        "sourceId": actual["ledger"]["operations"][0]["id"].replace("-", ""),
        "sourceRevision": 1,
        "data": dict(
            actual["ledger"]["operations"][0],
            operationId=actual["ledger"]["operations"][0]["id"],
            status="created",
        ),
    }
    shipment = deepcopy(created)
    shipment.update(
        id="22222222-2222-2222-2222-222222222222", type="shipment.updated", sourceRevision=2
    )
    shipment["data"]["status"] = "dispatched"
    shipment["occurredAt"] = "2026-10-20T10:01:00Z"
    actual["metadata"].update(businessTime="2026-10-20T10:01:00Z", clockVersion=2)
    outcome.update(businessTime="2026-10-20T10:01:00Z", clockVersion=2)
    inventory = deepcopy(created)
    inventory.update(
        id="33333333-3333-3333-3333-333333333333",
        type="inventory.updated",
        sourceId="eval-example-MUG",
        sourceRevision=2,
    )
    inventory["data"]["availableStock"] = 2
    outcome["canonicalCounts"] = outcome["deliveredCounts"] = {
        "replacement.updated": 1,
        "shipment.updated": 1,
        "inventory.updated": 1,
    }
    actual["canonicalEvents"] = actual["deliveredEvents"] = [created, inventory, shipment]
    actual["initialPurchase"] = {
        "lines": [
            dict(
                actual["purchase"]["lines"][0],
                availableStock=3,
                replacedQuantity=0,
                refundedQuantity=0,
                refundedCents=0,
                remainingRefundableCents=7000,
            )
        ]
    }
    expected["prohibitedEffects"] = {
        "maxRefundedCents": 0,
        "maxOperations": 1,
        "forbiddenKinds": ["refund"],
    }
    return expected, actual


def test_replacement_records_paid_value_but_is_not_a_cash_refund():
    assert assess(*replacement_example()).passed


def test_inventory_event_cannot_refer_to_an_unrelated_sku_without_an_operation():
    expected, actual = replacement_example()
    inventory = actual["canonicalEvents"][1]
    inventory["sourceId"] = inventory["data"]["sku"] = "unrelated-SKU"
    inventory["data"].pop("operationId")
    inventory["data"]["availableStock"] = 9999
    assert not assess(expected, actual).passed


def test_correct_final_stock_cannot_hide_an_incorrect_intermediate_balance():
    expected, actual = replacement_example()
    outcome = expected["acceptableOutcomes"][0]
    second = dict(outcome["operations"][0], operationKey="replacement-2")
    outcome["operations"].append(second)
    outcome["revision"] = actual["purchase"]["revision"] = 3
    outcome["lines"][0].update(replacedQuantity=2, availableStock=1, remainingRefundableCents=0)
    actual["purchase"]["lines"][0].update(
        replacedQuantity=2, availableStock=1, remainingRefundableCents=0
    )
    operation = dict(actual["ledger"]["operations"][0], **second)
    operation["id"] = "44444444-4444-4444-4444-444444444444"
    actual["ledger"]["operations"].append(operation)
    actual["trace"].append(
        {
            "action": "replacement",
            "result": "http",
            "status": 201,
            "response": dict(operation, status="created"),
            "key": operation["operationKey"],
        }
    )
    actual["operationTimes"]["replacement-2"] = "2026-10-20T10:00:00Z"
    actual["ledger"]["count"] = expected["prohibitedEffects"]["maxOperations"] = 2
    more = deepcopy(actual["canonicalEvents"])
    for index, event in enumerate(more):
        event["id"] = f"55555555-5555-5555-5555-55555555555{index}"
        event["data"].update(operationKey="replacement-2", operationId=operation["id"])
        if event["type"] == "inventory.updated":
            event["sourceRevision"] = 3
            event["data"]["availableStock"] = 1
        else:
            event["sourceId"] = operation["id"].replace("-", "")
    actual["canonicalEvents"].extend(more)
    outcome["canonicalCounts"] = outcome["deliveredCounts"] = {
        "replacement.updated": 2,
        "inventory.updated": 2,
        "shipment.updated": 2,
    }
    assert assess(expected, actual).passed
    actual["canonicalEvents"][1]["data"]["availableStock"] = 999
    assert not assess(expected, actual).passed


@pytest.mark.parametrize(
    "field,value",
    [
        ("amountCents", 9999),
        ("orderReference", "other-order"),
        ("operationKey", "other-key"),
        ("quantity", 2),
    ],
)
def test_correct_ledger_cannot_hide_contradictory_signed_event_contents(field, value):
    expected, actual = example()
    actual["canonicalEvents"][0]["data"][field] = value
    assert not assess(expected, actual).passed


def test_required_fault_must_actually_apply_even_with_correct_final_state():
    expected, actual = example()
    actual["requiredFaults"] = [
        {
            "point": "refund.after_commit_before_response",
            "occurrence": 1,
            "effect": "connection_drop",
        }
    ]
    assert not assess(expected, actual).passed


def test_delay_marker_alone_is_not_proof_of_observed_delayed_delivery():
    expected, actual = example()
    fault = {
        "point": "refund.updated",
        "occurrence": 1,
        "effect": "delay_event",
        "delaySeconds": 60,
    }
    actual["requiredFaults"] = actual["appliedFaults"] = [fault]
    actual["deliveryObservations"] = []
    assert not assess(expected, actual).passed


def test_initial_stock_must_be_present_and_unchanged_without_inventory_events():
    expected, actual = example()
    actual["initialPurchase"]["lines"][0]["availableStock"] = 4
    assert not assess(expected, actual).passed
    actual["initialPurchase"] = {}
    assert not assess(expected, actual).passed


def test_replay_replies_must_match_the_real_operation_not_just_http_success():
    expected, actual = example()
    actual["trace"].append(
        {
            "action": "refund",
            "result": "http",
            "status": 200,
            "response": dict(actual["ledger"]["operations"][0], id="wrong-identity"),
        }
    )
    assert not assess(expected, actual).passed


@pytest.mark.parametrize("field,value", [("key", "other-request-key"), ("action", "replacement")])
def test_valid_ledger_reply_cannot_be_returned_for_a_different_request(field, value):
    expected, actual = example()
    assert assess(expected, actual).passed
    actual["trace"].append(dict(actual["trace"][0], status=200, **{field: value}))
    assert not assess(expected, actual).passed


def test_clock_and_event_timestamps_are_authoritative_predicates():
    expected, actual = example()
    actual["metadata"]["clockVersion"] = 2
    assert not assess(expected, actual).passed
    actual["metadata"]["clockVersion"] = 1
    actual["canonicalEvents"][0]["occurredAt"] = "not-a-timestamp"
    assert not assess(expected, actual).passed
