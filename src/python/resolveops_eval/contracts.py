"""Strict cross-language JSON and UTC-time primitives (no business calculations)."""

import json
import math
from datetime import datetime, timedelta
from typing import Any


def decode_json(raw: str | bytes) -> Any:
    def reject(value: str) -> Any:
        raise ValueError("nonfinite_json_number")

    def finite(value: str) -> float:
        number = float(value)
        if not math.isfinite(number):
            raise ValueError("nonfinite_json_number")
        return number

    def unique(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
        result: dict[str, Any] = {}
        for key, value in pairs:
            if key in result:
                raise ValueError("duplicate_json_field")
            result[key] = value
        return result

    return json.loads(raw, parse_constant=reject, parse_float=finite, object_pairs_hook=unique)


def utc_time(value: Any) -> datetime:
    if not isinstance(value, str):
        raise ValueError("utc_timestamp_required")
    result = datetime.fromisoformat(value)
    if (
        result.tzinfo is None
        or result.utcoffset() != timedelta(0)
        or not 2000 <= result.year < 2100
    ):
        raise ValueError("bounded_utc_timestamp_required")
    return result
