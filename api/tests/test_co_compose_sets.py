"""组合写入步骤禁带字段：API 与 co/client 共用同一份夹具。"""

from __future__ import annotations

import json
from pathlib import Path

from u8co_api.co_compose import FORBIDDEN_STEP_KEYS

_SETS = json.loads(
    (Path(__file__).resolve().parents[2] / "co/client/tests/fixtures/compose_sets.json").read_text(encoding="utf-8")
)


def test_step_forbidden_keys() -> None:
    assert FORBIDDEN_STEP_KEYS == frozenset(_SETS["step_forbidden_keys"])
