import hashlib
import hmac
import json
from pathlib import Path
from uuid import UUID

import pytest
from resolveops_eval.runner import run_scenario, verify_envelope
from resolveops_eval.transport import EvaluationError, Response, SourceClient, TransportError

KEY = "independent-test-signing-key-32-plus"
TENANT = "11111111-1111-1111-1111-111111111111"
RUN = "5b7e2dd4-4594-49f3-b7ca-49d52d197722"


def test_signed_event_requires_exact_bytes_scope_and_version():
    payload = json.dumps(
        {
            "schemaVersion": 1,
            "occurredAt": "2026-10-20T10:00:00Z",
            "tenantId": TENANT,
            "scenarioId": RUN,
            "id": RUN,
            "sequence": 1,
            "sourceRevision": 1,
            "sourceId": RUN,
            "type": "refund.updated",
            "data": {},
        }
    )
    envelope = {
        "payload": payload,
        "signature": hmac.new(KEY.encode(), payload.encode(), hashlib.sha256).hexdigest(),
    }
    assert verify_envelope(envelope, KEY, TENANT, RUN)["sequence"] == 1
    with pytest.raises(EvaluationError, match="event_signature"):
        verify_envelope(dict(envelope, payload=payload + " "), KEY, TENANT, RUN)
    with pytest.raises(EvaluationError, match="event_scope"):
        verify_envelope(envelope, KEY, TENANT, "11111111-1111-1111-1111-111111111111")


def test_seed_response_loss_retries_original_namespace_without_resetting_state():
    scenario = json.loads(Path("eval/scenarios/refund-response-lost.json").read_text())
    scenario["steps"] = []
    scenario["definition"]["faults"] = []
    order = "eval-" + RUN.replace("-", "")
    metadata = {
        "id": RUN,
        "orderReference": order,
        "clockVersion": 1,
        "businessTime": "2026-10-20T10:00:00+00:00",
        "checksum": "A" * 64,
    }

    class LostSeedResponse(SourceClient):
        puts = 0

        def request(self, method, path, body=None, command_key=None):
            if method == "PUT":
                self.puts += 1
                if self.puts == 1:
                    raise TransportError("source_transport_uncertain")
                return Response(200, metadata)
            if "/purchases/" in path:
                return Response(200, {"reference": order, "revision": 1, "lines": []})
            if "/ledger?" in path:
                return Response(
                    200, {"count": 0, "refundedCents": 0, "operations": [], "hasMore": False}
                )
            if "/events?" in path or "/deliveries?" in path:
                return Response(200, {"events": [], "hasMore": False})
            if path.endswith("/faults"):
                return Response(200, {"appliedFaults": []})
            return Response(200, metadata)

    client = LostSeedResponse("http://localhost", "test-key", 3)
    result = run_scenario(scenario, client, KEY, UUID(RUN))
    assert result["orderReference"] == order
    assert client.puts == 2
