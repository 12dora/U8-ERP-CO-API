"""API 一侧的类型名单与 co/client 的 u8co_kinds 共用同一份夹具。"""

from __future__ import annotations

import json
from pathlib import Path
from typing import get_args

from u8co_api.co_models_arap import INVOICE_TYPES, ArapFlag
from u8co_api.co_models_notes_read import NoteType

_SETS = json.loads(
    (Path(__file__).resolve().parents[2] / "co/client/tests/fixtures/arap_sets.json").read_text(encoding="utf-8")
)


def test_arap_flag() -> None:
    assert get_args(ArapFlag) == tuple(_SETS["arap_flags"])


def test_invoice_types() -> None:
    assert INVOICE_TYPES == frozenset(_SETS["arap_audit_kinds"])


def test_note_type() -> None:
    assert get_args(NoteType) == tuple(_SETS["note_kinds"])
