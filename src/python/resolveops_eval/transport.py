"""Local-only HTTP boundary; credentials never accompany normal commerce calls."""

import http.client
import json
import socket
import threading
import time
from dataclasses import dataclass
from typing import Any
from urllib.parse import urlsplit

from .contracts import decode_json


class EvaluationError(Exception):
    """Sanitized evaluation failure, safe to include in reports."""

    def __init__(self, message: str, evidence: dict[str, Any] | None = None) -> None:
        super().__init__(message)
        self.evidence = evidence


class TransportError(EvaluationError):
    pass


@dataclass(frozen=True)
class Response:
    status: int
    body: dict[str, Any]
    retry_after: str | None = None


class SourceClient:
    def __init__(self, base_url: str, evaluator_key: str, timeout: float) -> None:
        url = urlsplit(base_url)
        if (
            url.scheme != "http"
            or url.hostname not in {"localhost", "127.0.0.1", "evaluation-source"}
            or url.path not in {"", "/"}
            or url.username
            or url.password
            or url.query
            or url.fragment
        ):
            raise EvaluationError("source_url_must_be_local_evaluation_http")
        self.host = url.hostname
        self.port = url.port or 80
        self.key = evaluator_key
        self.timeout = timeout
        self.deadline = float("inf")

    def request(
        self,
        method: str,
        path: str,
        body: dict[str, Any] | None = None,
        command_key: str | None = None,
    ) -> Response:
        if not path.startswith("/") or path.startswith("//"):
            raise EvaluationError("invalid_relative_path")
        remaining = self.deadline - time.monotonic()
        if remaining <= 0:
            raise EvaluationError("experiment_timeout")
        headers = {"Content-Type": "application/json"}
        if path.startswith("/internal/evaluator/v1/"):
            headers["X-Evaluator-Key"] = self.key
        if command_key is not None:
            headers["Idempotency-Key"] = command_key
        connection = http.client.HTTPConnection(
            self.host, self.port, timeout=min(self.timeout, remaining)
        )
        request_deadline = min(self.deadline, time.monotonic() + self.timeout)
        timer: threading.Timer | None = None
        try:
            connection.connect()
            connected_socket = connection.sock

            def abort() -> None:
                if connected_socket is not None:
                    try:
                        connected_socket.shutdown(socket.SHUT_RDWR)
                    except OSError:
                        pass

            timer = threading.Timer(max(0, request_deadline - time.monotonic()), abort)
            timer.daemon = True
            timer.start()
            connection.request(
                method, path, json.dumps(body) if body is not None else None, headers
            )
            response = connection.getresponse()
            raw = response.read(8 * 1024 * 1024 + 1)
            if time.monotonic() >= request_deadline:
                raise TransportError("source_transport_uncertain")
            if len(raw) > 8 * 1024 * 1024:
                raise EvaluationError("source_response_too_large")
            # Never follow a redirect (including one carrying evaluator credentials).
            value = decode_json(raw) if raw else {}
            if not isinstance(value, dict):
                raise EvaluationError("invalid_source_json_object")
            return Response(response.status, value, response.getheader("Retry-After"))
        except (OSError, http.client.HTTPException) as exc:
            raise TransportError("source_transport_uncertain") from exc
        except (ValueError, UnicodeError) as exc:
            raise EvaluationError("invalid_source_json") from exc
        finally:
            if timer is not None:
                timer.cancel()
            connection.close()
