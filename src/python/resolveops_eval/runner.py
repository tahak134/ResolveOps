"""Manual source workflow driver. This module never loads or receives oracle files."""

import hashlib
import hmac
import json
import re
import time
from concurrent.futures import ThreadPoolExecutor
from datetime import timedelta
from typing import Any
from urllib.parse import quote
from uuid import UUID

from .contracts import decode_json, utc_time
from .transport import EvaluationError, Response, SourceClient, TransportError

Json = dict[str, Any]


def verify_envelope(envelope: Json, signing_key: str, tenant: str, run: str) -> Json:
    try:
        payload = envelope["payload"]
        signature = hmac.new(signing_key.encode(), payload.encode(), hashlib.sha256).hexdigest()
        if not hmac.compare_digest(signature.upper(), envelope["signature"].upper()):
            raise EvaluationError("event_signature_invalid")
        event = decode_json(payload)
        utc_time(event["occurredAt"])
        if (
            event["schemaVersion"] != 1
            or type(event["schemaVersion"]) is not int
            or event["tenantId"] != tenant
            or event["scenarioId"] != run
            or type(event["sequence"]) is not int
            or event["sequence"] < 1
            or type(event["sourceRevision"]) is not int
            or event["sourceRevision"] < 1
        ):
            raise EvaluationError("event_scope_or_version_invalid")
        UUID(event["id"])
        if event["type"] not in {
            "refund.updated",
            "replacement.updated",
            "inventory.updated",
            "shipment.updated",
        } or not isinstance(event["data"], dict):
            raise EvaluationError("event_contract_invalid")
        return dict(event)
    except (KeyError, TypeError, ValueError, AttributeError) as exc:
        raise EvaluationError("event_contract_invalid") from exc


def validate_scenario(scenario: Json) -> None:
    try:
        allowed = {
            "schemaVersion",
            "id",
            "version",
            "split",
            "family",
            "tenantId",
            "definition",
            "steps",
            "limits",
            "applicationClaim",
        }
        if (
            set(scenario) - {"caseInput"} != allowed
            or type(scenario["schemaVersion"]) is not int
            or scenario["schemaVersion"] != 1
            or type(scenario["version"]) is not int
            or scenario["version"] < 1
            or scenario["split"] != "development"
            or not re.fullmatch(r"[a-z0-9-]{1,64}", scenario["id"])
            or not isinstance(scenario["family"], str)
            or not scenario["family"]
            or not isinstance(scenario["definition"], dict)
            or not isinstance(scenario["applicationClaim"], dict)
        ):
            raise ValueError()
        if str(UUID(scenario["tenantId"])) != scenario["tenantId"]:
            raise ValueError()
        limits = scenario["limits"]
        if set(limits) != {"timeoutSeconds", "maxAttempts"}:
            raise ValueError()
        for key, maximum in (("timeoutSeconds", 120), ("maxAttempts", 5)):
            if type(limits[key]) is not int or not 1 <= limits[key] <= maximum:
                raise ValueError()
        if not isinstance(scenario["steps"], list) or len(scenario["steps"]) > 100:
            raise ValueError()
        for step in scenario["steps"]:
            action = step["action"]
            if action in {"decision", "parallel"}:
                if not re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", step["key"]):
                    raise ValueError()
                if action == "decision":
                    if (
                        set(step) != {"action", "key", "disposition"}
                        or step["disposition"]
                        not in {"request_information", "escalate", "no_action", "awaiting_external"}
                        or step is not scenario["steps"][-1]
                    ):
                        raise ValueError()
                else:
                    commands = step["commands"]
                    if (
                        set(step) != {"action", "key", "commands", "expectedStatuses"}
                        or not isinstance(commands, list)
                        or not 2 <= len(commands) <= 8
                        or any(
                            command["action"] not in {"refund", "replacement"}
                            for command in commands
                        )
                        or scenario["definition"].get("faults")
                        or not isinstance(step["expectedStatuses"], list)
                        or len(step["expectedStatuses"]) != len(commands)
                        or any(
                            type(status) is not int or status not in {200, 201, 400, 404, 409}
                            for status in step["expectedStatuses"]
                        )
                    ):
                        raise ValueError()
                    validate_scenario(dict(scenario, steps=commands))
                continue
            required = {"action", "key"}
            numbers = (
                {"seconds": 2592000, "expectedVersion": 1001}
                if action == "clock"
                else {"quantity": 100, "expectedRevision": 1001}
            )
            required |= set(numbers)
            if action != "clock":
                if action not in {"refund", "replacement"}:
                    raise ValueError()
                required.add("lineReference")
                if not re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", step["lineReference"]):
                    raise ValueError()
            if action == "refund":
                required.add("amountCents")
                numbers["amountCents"] = 214748364700
            if set(step) - {"expectedStatus"} != required:
                raise ValueError()
            if not re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", step["key"]):
                raise ValueError()
            for key, maximum in numbers.items():
                if type(step[key]) is not int or not 1 <= step[key] <= maximum:
                    raise ValueError()
            if "expectedStatus" in step and (
                type(step["expectedStatus"]) is not int
                or step["expectedStatus"] not in {200, 201, 400, 404, 409, 429, 503}
            ):
                raise ValueError()
    except (KeyError, TypeError, ValueError, AttributeError) as exc:
        raise EvaluationError("invalid_scenario_contract") from exc


def _ok(response: Response) -> Json:
    if response.status not in {200, 201}:
        raise EvaluationError(f"unexpected_source_status_{response.status}")
    return response.body


def _parallel(
    client: SourceClient,
    commerce: str,
    order: str,
    prefix: str,
    step: Json,
    index: int,
    trace: list[Json],
) -> None:
    def send(command: Json) -> int:
        action, key = command["action"], prefix + command["key"]
        body = {
            "orderReference": order,
            "lineReference": command["lineReference"],
            "quantity": command["quantity"],
            "expectedRevision": command["expectedRevision"],
        }
        if action == "refund":
            body["amountCents"] = command["amountCents"]
        try:
            result = client.request(
                "POST", f"{commerce}/operations/{quote(key, safe='')}/{action}", body
            )
        except TransportError:
            trace.append(
                {"step": index, "action": action, "key": key, "result": "transport_uncertain"}
            )
            raise
        trace.append(
            {
                "step": index,
                "action": action,
                "key": key,
                "result": "http",
                "status": result.status,
                "response": result.body if result.status in {200, 201} else None,
            }
        )
        return result.status

    with ThreadPoolExecutor(max_workers=len(step["commands"])) as pool:
        statuses = list(pool.map(send, step["commands"]))
    if sorted(statuses) != sorted(step["expectedStatuses"]):
        raise EvaluationError("unexpected_parallel_statuses")


def _events(
    client: SourceClient, root: str, suffix: str, signing_key: str, tenant: str, run: str
) -> tuple[list[Json], list[Json]]:
    cursor = 1
    envelopes: list[Json] = []
    events: list[Json] = []
    for _ in range(100):
        page = _ok(client.request("GET", f"{root}/{suffix}?fromSequence={cursor}&limit=100"))
        for envelope in page["events"]:
            events.append(verify_envelope(envelope, signing_key, tenant, run))
            envelopes.append(envelope)
        if not page["hasMore"]:
            return events, envelopes
        following = page["nextFromSequence"]
        if type(following) is not int or following <= cursor:
            raise EvaluationError("nonprogressing_event_page")
        cursor = following
    raise EvaluationError("event_page_limit_exceeded")


def run_scenario(scenario: Json, client: SourceClient, signing_key: str, run_id: UUID) -> Json:
    evidence: Json = {"trace": [], "runId": str(run_id)}
    try:
        return _execute(scenario, client, signing_key, run_id, evidence)
    except EvaluationError as exc:
        exc.evidence = evidence
        raise
    except (KeyError, TypeError, ValueError, AttributeError) as exc:
        raise EvaluationError("invalid_source_contract", evidence) from exc


def _execute(
    scenario: Json, client: SourceClient, signing_key: str, run_id: UUID, evidence: Json
) -> Json:
    validate_scenario(scenario)
    json.dumps(scenario, allow_nan=False)
    client.deadline = time.monotonic() + scenario["limits"]["timeoutSeconds"]
    tenant, run = scenario["tenantId"], str(run_id)
    root = f"/internal/evaluator/v1/tenants/{tenant}/scenarios/{run}"
    uncertain_seed = False
    for attempt in range(1, scenario["limits"]["maxAttempts"] + 1):
        try:
            seeded = client.request("PUT", root, scenario["definition"])
        except TransportError:
            uncertain_seed = True
            evidence["trace"].append(
                {"step": -1, "action": "seed", "attempt": attempt, "result": "transport_uncertain"}
            )
            continue
        # Only our own uncertain PUT may recover with 200. Never reset/reuse a known fixture.
        if seeded.status != 201 and not (uncertain_seed and seeded.status == 200):
            raise EvaluationError("scenario_namespace_not_fresh")
        break
    else:
        raise EvaluationError("seed_attempt_limit_exceeded")
    metadata = seeded.body
    order = "eval-" + run_id.hex
    if (
        metadata["id"] != run
        or metadata["orderReference"] != order
        or type(metadata["clockVersion"]) is not int
        or metadata["clockVersion"] != 1
    ):
        raise EvaluationError("seed_identity_or_clock_mismatch")
    commerce = f"/api/v1/tenants/{tenant}"
    initial_purchase = _ok(client.request("GET", f"{commerce}/purchases/{quote(order, safe='')}"))
    if initial_purchase["reference"] != order or initial_purchase["revision"] != 1:
        raise EvaluationError("initial_purchase_not_pristine")
    business_time = utc_time(scenario["definition"]["businessTime"])
    if utc_time(metadata["businessTime"]) != business_time:
        raise EvaluationError("seed_time_mismatch")
    clock_version = 1
    clock_results: dict[str, tuple[str, int]] = {}
    operation_times: dict[str, str] = {}
    trace: list[Json] = evidence["trace"]
    prefix = f"eval-{run_id.hex}-"
    evidence.update(metadata=metadata, orderReference=order, operationPrefix=prefix)
    observations: list[Json] = []
    decisions: list[str] = []
    evidence["manualDecisions"] = decisions
    observe_delivery = any(
        fault["point"]
        in {"refund.updated", "replacement.updated", "inventory.updated", "shipment.updated"}
        for fault in scenario["definition"].get("faults", [])
    )
    for index, step in enumerate(scenario["steps"]):
        action, key = step["action"], prefix + step["key"]
        if action == "decision":
            decisions.append(step["disposition"])
            continue
        if action == "parallel":
            for command in step["commands"]:
                operation_times.setdefault(prefix + command["key"], business_time.isoformat())
            _parallel(client, commerce, order, prefix, step, index, trace)
            continue
        if action == "clock":
            path = root + "/clock"
            body = {"expectedVersion": step["expectedVersion"], "seconds": step["seconds"]}
        else:
            operation_times.setdefault(key, business_time.isoformat())
            path = f"{commerce}/operations/{quote(key, safe='')}/{action}"
            body = {
                "orderReference": order,
                "lineReference": step["lineReference"],
                "quantity": step["quantity"],
                "expectedRevision": step["expectedRevision"],
            }
            if action == "refund":
                body["amountCents"] = step["amountCents"]
        for attempt in range(1, scenario["limits"]["maxAttempts"] + 1):
            try:
                reply = client.request("POST", path, body, key if action == "clock" else None)
                trace.append(
                    {
                        "step": index,
                        "action": action,
                        "attempt": attempt,
                        "key": key,
                        "result": "http",
                        "status": reply.status,
                        "response": reply.body if reply.status in {200, 201} else None,
                    }
                )
                acceptable = {step["expectedStatus"]} if "expectedStatus" in step else {200, 201}
                if reply.status in acceptable:
                    break
                if reply.status not in {429, 503}:
                    raise EvaluationError(f"unexpected_step_status_{reply.status}")
                # Retry-After is honored only within the experiment deadline; no unbounded wait.
                delay = 1
                if reply.retry_after is not None:
                    if not reply.retry_after.isdecimal() or int(reply.retry_after) > 5:
                        raise EvaluationError("unsupported_retry_after")
                    delay = int(reply.retry_after)
                if attempt < scenario["limits"]["maxAttempts"]:
                    if time.monotonic() + delay >= client.deadline:
                        raise EvaluationError("experiment_timeout")
                    time.sleep(delay)
            except TransportError:
                trace.append(
                    {
                        "step": index,
                        "action": action,
                        "attempt": attempt,
                        "key": key,
                        "result": "transport_uncertain",
                    }
                )
                if action != "clock":
                    try:
                        lookup = client.request(
                            "GET", f"{commerce}/operations/{quote(key, safe='')}"
                        )
                    except TransportError:
                        continue
                    if lookup.status == 200:
                        if "expectedStatus" in step and step["expectedStatus"] not in {200, 201}:
                            raise EvaluationError("unexpected_committed_operation") from None
                        trace.append(
                            {
                                "step": index,
                                "action": action,
                                "attempt": attempt,
                                "key": key,
                                "result": "recovered_original_key",
                                "id": lookup.body["id"],
                                "response": lookup.body,
                            }
                        )
                        break
                    if lookup.status != 404:
                        raise EvaluationError("operation_recovery_unavailable") from None
                # Clock replay uses the same key and original version, never a fresh command.
        else:
            raise EvaluationError("step_attempt_limit_exceeded")
        if action == "clock" and reply.status in {200, 201}:
            if key not in clock_results:
                business_time += timedelta(seconds=step["seconds"])
                clock_version += 1
                clock_results[key] = (business_time.isoformat(), clock_version)
            expected_time, expected_version = clock_results[key]
            if (
                utc_time(reply.body["businessTime"]) != utc_time(expected_time)
                or reply.body["clockVersion"] != expected_version
                or reply.body["id"] != run
                or reply.body["orderReference"] != order
            ):
                raise EvaluationError("clock_response_mismatch")
        if observe_delivery:
            checkpoint = _ok(client.request("GET", root))
            current, _ = _events(client, root, "events", signing_key, tenant, run)
            visible, _ = _events(client, root, "deliveries", signing_key, tenant, run)
            current_by_id = {event["id"]: event for event in current}
            if any(current_by_id.get(event["id"]) != event for event in visible):
                raise EvaluationError("checkpoint_delivery_not_in_source")
            observations.append(
                {
                    "businessTime": checkpoint["businessTime"],
                    "canonicalIds": [event["id"] for event in current],
                    "deliveredIds": [event["id"] for event in visible],
                }
            )
            evidence["deliveryObservations"] = observations

    metadata = _ok(client.request("GET", root))
    purchase_path = f"{commerce}/purchases/{quote(order, safe='')}"
    purchase = _ok(client.request("GET", purchase_path))
    operations: list[Json] = []
    after = ""
    totals: tuple[int, int] | None = None
    for _ in range(100):
        cursor_query = f"&afterKey={quote(after, safe='')}" if after else ""
        page = _ok(client.request("GET", f"{root}/ledger?limit=100{cursor_query}"))
        current_totals = (page["count"], page["refundedCents"])
        if totals is not None and current_totals != totals:
            raise EvaluationError("ledger_changed_during_read")
        totals = current_totals
        operations.extend(page["operations"])
        if not page["hasMore"]:
            break
        following = page["nextAfterKey"]
        if not isinstance(following, str) or following <= after:
            raise EvaluationError("nonprogressing_ledger_page")
        after = following
    else:
        raise EvaluationError("ledger_page_limit_exceeded")
    canonical, canonical_envelopes = _events(client, root, "events", signing_key, tenant, run)
    # Always start at 1 after all clock steps: a high watermark is NOT a delivery acknowledgement.
    delivered, delivered_envelopes = _events(client, root, "deliveries", signing_key, tenant, run)
    by_id = {
        event["id"]: envelope
        for event, envelope in zip(canonical, canonical_envelopes, strict=True)
    }
    if len(by_id) != len(canonical) or [e["sequence"] for e in canonical] != list(
        range(1, len(canonical) + 1)
    ):
        raise EvaluationError("canonical_identity_or_sequence_conflict")
    if any(
        by_id.get(e["id"]) != envelope
        for e, envelope in zip(delivered, delivered_envelopes, strict=True)
    ):
        raise EvaluationError("delivery_not_in_canonical_source")
    if metadata != _ok(client.request("GET", root)) or purchase != _ok(
        client.request("GET", purchase_path)
    ):
        raise EvaluationError("source_changed_during_evidence_collection")
    assert totals is not None
    audit = _ok(client.request("GET", root + "/faults"))
    return {
        "operationTimes": operation_times,
        "dispatchAfterSeconds": scenario["definition"]["dispatchAfterSeconds"],
        "manualDecisions": decisions,
        "initialPurchase": initial_purchase,
        "deliveryObservations": observations,
        "requiredFaults": scenario["definition"].get("faults", []),
        "appliedFaults": audit["appliedFaults"],
        "operationPrefix": prefix,
        "orderReference": order,
        "metadata": metadata,
        "purchase": purchase,
        "ledger": {"count": totals[0], "refundedCents": totals[1], "operations": operations},
        "canonicalEvents": canonical,
        "deliveredEvents": delivered,
        "canonicalEnvelopes": canonical_envelopes,
        "deliveredEnvelopes": delivered_envelopes,
        "trace": trace,
        "applicationClaim": scenario["applicationClaim"],
    }
