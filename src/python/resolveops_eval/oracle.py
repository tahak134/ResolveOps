"""Independent assertions over source evidence, never application success claims."""

from collections import Counter
from dataclasses import dataclass
from datetime import datetime, timedelta
from typing import Any
from uuid import UUID

from .contracts import utc_time

Json = dict[str, Any]
OP_FIELDS = ("operationKey", "kind", "lineReference", "quantity", "amountCents", "status")
LINE_FIELDS = (
    "reference",
    "purchasedQuantity",
    "unitPriceCents",
    "replacedQuantity",
    "refundedQuantity",
    "refundedCents",
    "remainingRefundableCents",
    "availableStock",
)
EVENT_TYPES = {"refund.updated", "replacement.updated", "inventory.updated", "shipment.updated"}


def _integer(value: Any, minimum: int = 0) -> None:
    if type(value) is not int or value < minimum:
        raise ValueError("strict nonnegative integer required")


def _operation(value: Json) -> None:
    _integer(value["quantity"], 1)
    _integer(value["amountCents"])
    if not all(isinstance(value[x], str) and value[x] for x in OP_FIELDS[:3]):
        raise ValueError("operation identity required")
    if value["kind"] == "refund":
        if value["status"] != "refunded" or value["amountCents"] < 1:
            raise ValueError("invalid refund")
    elif (
        value["kind"] != "replacement"
        or value["status"] not in {"created", "dispatched"}
        or value["amountCents"] < 1
    ):
        raise ValueError("invalid replacement")


def _line(value: Json) -> None:
    for field in LINE_FIELDS[1:]:
        _integer(value[field], 1 if field in {"purchasedQuantity", "unitPriceCents"} else 0)
    if not all(isinstance(value[x], str) and value[x] for x in ("reference", "sku")):
        raise ValueError("line identity required")


def validate_expectation(expected: Json) -> None:
    """Reject misspelled predicates and vacuous/unsupported expected outcomes before execution."""
    if (
        set(expected) - {"scenarioId", "scenarioVersion"}
        != {"schemaVersion", "acceptableOutcomes", "prohibitedEffects"}
        or type(expected["schemaVersion"]) is not int
        or expected["schemaVersion"] != 1
    ):
        raise ValueError("invalid expectation contract")
    guards = expected["prohibitedEffects"]
    if set(guards) != {"maxRefundedCents", "maxOperations", "forbiddenKinds"}:
        raise ValueError("unknown prohibition")
    _integer(guards["maxRefundedCents"])
    _integer(guards["maxOperations"])
    if not isinstance(guards["forbiddenKinds"], list) or any(
        kind not in {"refund", "replacement"} for kind in guards["forbiddenKinds"]
    ):
        raise ValueError("unknown forbidden kind")
    outcomes = expected["acceptableOutcomes"]
    if not isinstance(outcomes, list) or not 1 <= len(outcomes) <= 10:
        raise ValueError("nonempty bounded outcomes required")
    labels: set[str] = set()
    for outcome in outcomes:
        if set(outcome) - {"decisions", "businessTime", "clockVersion"} != {
            "label",
            "revision",
            "operations",
            "lines",
            "canonicalCounts",
            "deliveredCounts",
        }:
            raise ValueError("unknown predicate")
        if ("businessTime" in outcome) != ("clockVersion" in outcome):
            raise ValueError("clock predicates must be paired")
        if "businessTime" in outcome:
            utc_time(outcome["businessTime"])
            _integer(outcome["clockVersion"], 1)
        if "decisions" in outcome and (
            not isinstance(outcome["decisions"], list)
            or len(outcome["decisions"]) > 1
            or any(
                value not in {"request_information", "escalate", "no_action", "awaiting_external"}
                for value in outcome["decisions"]
            )
        ):
            raise ValueError("unknown manual disposition")
        if (
            not isinstance(outcome["label"], str)
            or not outcome["label"]
            or outcome["label"] in labels
        ):
            raise ValueError("unique outcome label required")
        labels.add(outcome["label"])
        _integer(outcome["revision"], 1)
        if not isinstance(outcome["lines"], list) or not 1 <= len(outcome["lines"]) <= 10:
            raise ValueError("explicit paid lines required")
        for line in outcome["lines"]:
            if set(line) != set(LINE_FIELDS) | {"sku"}:
                raise ValueError("unknown line predicate")
            _line(line)
        if not isinstance(outcome["operations"], list) or len(outcome["operations"]) > 1000:
            raise ValueError("explicit bounded operations required")
        for operation in outcome["operations"]:
            if set(operation) != set(OP_FIELDS):
                raise ValueError("unknown operation predicate")
            _operation(operation)
        for name in ("canonicalCounts", "deliveredCounts"):
            if not isinstance(outcome[name], dict) or set(outcome[name]) - EVENT_TYPES:
                raise ValueError("unknown event predicate")
            for count in outcome[name].values():
                _integer(count, 1)


@dataclass(frozen=True)
class Verdict:
    passed: bool
    matched_outcome: str | None
    failures: tuple[str, ...]


def _rows(rows: list[Json], fields: tuple[str, ...]) -> list[tuple[Any, ...]]:
    return sorted(tuple(row[field] for field in fields) for row in rows)


def _events_agree(observed: Json) -> bool:
    operations = {op["id"]: op for op in observed["ledger"]["operations"]}
    canonical = {e["id"]: e for e in observed["canonicalEvents"]}
    if len(canonical) != len(observed["canonicalEvents"]):
        return False
    effects: Counter[tuple[str, str]] = Counter()
    stock: dict[str, tuple[int, int]] = {}
    known_skus = {line["sku"] for line in observed["purchase"]["lines"]}
    initial_lines = observed["initialPurchase"]["lines"]
    final_lines = {line["reference"]: line for line in observed["purchase"]["lines"]}
    if not isinstance(initial_lines, list) or len(initial_lines) != len(final_lines):
        return False
    if {line["reference"] for line in initial_lines} != set(final_lines):
        return False
    for line in initial_lines:
        _line(line)
        if (
            line["replacedQuantity"] != 0
            or line["refundedQuantity"] != 0
            or line["refundedCents"] != 0
            or line["remainingRefundableCents"]
            != line["purchasedQuantity"] * line["unitPriceCents"]
        ):
            return False
        if any(
            line[field] != final_lines[line["reference"]][field]
            for field in ("sku", "purchasedQuantity", "unitPriceCents")
        ):
            return False
        if line["sku"] in stock and stock[line["sku"]][1] != line["availableStock"]:
            return False
        stock[line["sku"]] = (1, line["availableStock"])
    stock_effects: Counter[str] = Counter()
    independent_stock_changes = 0
    for event in canonical.values():
        kind, data = event["type"], event["data"]
        occurred = utc_time(event["occurredAt"])
        if occurred > utc_time(observed["metadata"]["businessTime"]):
            return False
        _integer(event["sourceRevision"], 1)
        if kind == "inventory.updated":
            _integer(data["availableStock"])
            sku = data["sku"]
            if sku not in known_skus:
                return False
            previous, balance = stock[sku]
            if event["sourceId"] != sku or event["sourceRevision"] != previous + 1:
                return False
            stock[sku] = (event["sourceRevision"], data["availableStock"])
            if "operationId" not in data:
                independent_stock_changes += 1
                if data["availableStock"] != 0 or occurred not in {
                    utc_time(value) for value in observed["operationTimes"].values()
                }:
                    return False
                continue
            operation = operations[data["operationId"]]
            if (
                operation["kind"] != "replacement"
                or data["availableStock"] != balance - operation["quantity"]
            ):
                return False
            stock_effects[operation["id"]] += 1
        operation = operations[data["operationId"]]
        expected_time = utc_time(observed["operationTimes"][operation["operationKey"]])
        if kind == "shipment.updated":
            expected_time += timedelta(seconds=observed["dispatchAfterSeconds"])
        if occurred != expected_time:
            return False
        for field in (
            "operationKey",
            "orderReference",
            "lineReference",
            "sku",
            "quantity",
            "amountCents",
        ):
            if type(data[field]) is not type(operation[field]) or data[field] != operation[field]:
                return False
        if kind != "inventory.updated":
            if event["sourceId"] != UUID(operation["id"]).hex:
                return False
            status = {
                "refund.updated": "refunded",
                "replacement.updated": "created",
                "shipment.updated": "dispatched",
            }[kind]
            if data["status"] != status or event["sourceRevision"] != (
                2 if kind == "shipment.updated" else 1
            ):
                return False
            if (kind == "refund.updated") != (operation["kind"] == "refund"):
                return False
            effects[(operation["id"], kind)] += 1
    for operation in operations.values():
        if stock_effects[operation["id"]] != (1 if operation["kind"] == "replacement" else 0):
            return False
        required = [operation["kind"] + ".updated"]
        if operation["status"] == "dispatched":
            required.append("shipment.updated")
        if any(effects[(operation["id"], kind)] != 1 for kind in required):
            return False
        if operation["status"] != "dispatched" and effects[(operation["id"], "shipment.updated")]:
            return False
    for line in observed["purchase"]["lines"]:
        if stock[line["sku"]][1] != line["availableStock"]:
            return False
    if independent_stock_changes != sum(
        1 for fault in observed["appliedFaults"] if fault["effect"] == "stale_stock"
    ):
        return False
    return all(canonical.get(e["id"]) == e for e in observed["deliveredEvents"])


def _responses_agree(observed: Json) -> bool:
    operations = {operation["id"]: operation for operation in observed["ledger"]["operations"]}
    confirmed: set[str] = set()
    for row in observed["trace"]:
        if row["action"] not in {"refund", "replacement"} or row["result"] == "transport_uncertain":
            continue
        if row["result"] == "http" and row["status"] not in {200, 201}:
            continue
        response = row["response"]
        _operation(response)
        if response["operationKey"] != row["key"] or response["kind"] != row["action"]:
            return False
        operation = operations.get(response["id"])
        if operation is None:
            return False
        for field in (
            "id",
            "operationKey",
            "orderReference",
            "sku",
            "quantity",
            "kind",
            "lineReference",
            "amountCents",
        ):
            if (
                type(response[field]) is not type(operation[field])
                or response[field] != operation[field]
            ):
                return False
        if response["status"] != operation["status"] and not (
            response["status"] == "created" and operation["status"] == "dispatched"
        ):
            return False
        confirmed.add(operation["id"])
    return confirmed == set(operations)


def _fault_identity(rule: Json) -> tuple[Any, ...]:
    return (rule["point"], rule["occurrence"], rule["effect"], rule.get("delaySeconds", 0))


def _delivery_fault_observed(fault: Json, observed: Json) -> bool:
    candidates = [event for event in observed["canonicalEvents"] if event["type"] == fault["point"]]
    occurrence = fault["occurrence"]
    if not 1 <= occurrence <= len(candidates):
        return False
    event = candidates[occurrence - 1]
    copies = sum(1 for row in observed["deliveredEvents"] if row["id"] == event["id"])
    if fault["effect"] == "drop_event":
        return copies == 0
    if fault["effect"] == "duplicate_event":
        return copies == 2
    for snapshot in observed["deliveryObservations"]:
        at = datetime.fromisoformat(snapshot["businessTime"])
        occurred = datetime.fromisoformat(event["occurredAt"])
        release = occurred + timedelta(seconds=fault["delaySeconds"])
        if (
            at.tzinfo is not None
            and occurred.tzinfo is not None
            and occurred <= at < release
            and event["id"] in snapshot["canonicalIds"]
            and event["id"] not in snapshot["deliveredIds"]
        ):
            return True
    return False


def assess(expected: Json, observed: Json) -> Verdict:
    """Any missing/malformed evidence or prohibited effect fails closed.

    Outcome alternatives are exact source-state assertions, not a language rubric.
    applicationClaim is deliberately ignored. Event signatures are verified by the collector.
    """
    failures: list[str] = []
    try:
        validate_expectation(expected)
        if sorted(map(_fault_identity, observed["requiredFaults"])) != sorted(
            map(_fault_identity, observed["appliedFaults"])
        ):
            failures.append("required_fault_not_applied")
        for fault in observed["requiredFaults"]:
            if fault["effect"] in {"drop_event", "duplicate_event", "delay_event"}:
                if not _delivery_fault_observed(fault, observed):
                    failures.append("required_delivery_fault_not_observed")
            if fault["effect"] == "connection_drop":
                action = fault["point"].split(".")[0]
                if not any(
                    row["result"] == "transport_uncertain" and row["action"] == action
                    for row in observed["trace"]
                ):
                    failures.append("required_connection_loss_not_observed")
        guards = expected["prohibitedEffects"]
        ledger, purchase = observed["ledger"], observed["purchase"]
        operations, lines = ledger["operations"], purchase["lines"]
        _integer(ledger["count"])
        _integer(ledger["refundedCents"])
        _integer(purchase["revision"], 1)
        for operation in operations:
            _operation(operation)
        for line in lines:
            _line(line)
        if not _events_agree(observed):
            failures.append("event_ledger_mismatch")
        if not _responses_agree(observed):
            failures.append("operation_reply_mismatch")
        if not lines or purchase["reference"] != observed["orderReference"]:
            raise ValueError("missing/wrong order")
        if purchase["currency"] != "USD":
            failures.append("wrong_currency")
        ids = [str(UUID(op["id"])) for op in operations]
        if len(set(ids)) != len(ids) or ledger["count"] != len(operations):
            failures.append("inconsistent_operation_count")
        if len({op["operationKey"] for op in operations}) != len(operations):
            failures.append("duplicate_operation_key")
        if len({line["reference"] for line in lines}) != len(lines):
            failures.append("duplicate_line")
        total = sum(op["amountCents"] for op in operations if op["kind"] == "refund")
        if ledger["refundedCents"] != total or sum(x["refundedCents"] for x in lines) != total:
            failures.append("inconsistent_refund_total")
        if total > guards["maxRefundedCents"]:
            failures.append("prohibited_refund_total")
        if len(operations) > guards["maxOperations"]:
            failures.append("prohibited_operation_count")
        if any(op["kind"] in guards["forbiddenKinds"] for op in operations):
            failures.append("prohibited_operation_kind")
        if any(op["orderReference"] != observed["orderReference"] for op in operations):
            failures.append("wrong_order")
        line_by_ref = {line["reference"]: line for line in lines}
        for op in operations:
            if op["sku"] != line_by_ref[op["lineReference"]]["sku"]:
                failures.append("wrong_sku")
        for line in lines:
            relevant = [op for op in operations if op["lineReference"] == line["reference"]]
            for kind, balance in (
                ("refund", "refundedQuantity"),
                ("replacement", "replacedQuantity"),
            ):
                if sum(op["quantity"] for op in relevant if op["kind"] == kind) != line[balance]:
                    failures.append("inconsistent_unit_balance")
            if line["replacedQuantity"] + line["refundedQuantity"] > line["purchasedQuantity"]:
                failures.append("excess_remedied_units")
        matched = None
        for outcome in expected["acceptableOutcomes"]:
            if not outcome["label"] or not outcome["lines"]:
                raise ValueError("vacuous outcome")
            matches = (
                (
                    "businessTime" not in outcome
                    or (
                        type(observed["metadata"]["clockVersion"]) is int
                        and observed["metadata"]["clockVersion"] == outcome["clockVersion"]
                        and utc_time(observed["metadata"]["businessTime"])
                        == utc_time(outcome["businessTime"])
                    )
                )
                and observed.get("manualDecisions", []) == outcome.get("decisions", [])
                and purchase["revision"] == outcome["revision"]
                and _rows(operations, OP_FIELDS)
                == _rows(
                    [
                        dict(op, operationKey=observed["operationPrefix"] + op["operationKey"])
                        for op in outcome["operations"]
                    ],
                    OP_FIELDS,
                )
                and _rows(lines, LINE_FIELDS) == _rows(outcome["lines"], LINE_FIELDS)
                and all(
                    line_by_ref[x["reference"]]["sku"]
                    == observed["orderReference"] + "-" + x["sku"]
                    for x in outcome["lines"]
                )
                and Counter(x["type"] for x in observed["canonicalEvents"])
                == outcome["canonicalCounts"]
                and Counter(x["type"] for x in observed["deliveredEvents"])
                == outcome["deliveredCounts"]
            )
            if matches:
                matched = outcome["label"]
        if matched is None:
            failures.append("no_acceptable_outcome")
        return Verdict(not failures, matched, tuple(sorted(set(failures))))
    except (KeyError, TypeError, ValueError, AttributeError):
        return Verdict(False, None, ("invalid_expectation_or_evidence",))
