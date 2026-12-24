"""写操作目录与请求 → 编号：API 自带的目录与桥的相同，逐条重放与桥共用的请求向量。不访问网络。"""

from __future__ import annotations

import json
from pathlib import Path

import pytest
from u8co_api.write_operation_ids import audits_first, operations_of
from u8co_api.write_operations import closed_reason

_ROOT = Path(__file__).resolve().parents[2]
_BRIDGE_FILE = _ROOT / "co/bridge/res/write-operations.json"
_API_FILE = _ROOT / "api/u8co_api/write_operations.json"
_FIXTURES = _ROOT / "co/client/tests/fixtures"
VECTORS = json.loads((_FIXTURES / "write_operation_vectors.json").read_text(encoding="utf-8"))
ROWS = json.loads(_API_FILE.read_text(encoding="utf-8"))["operations"]
DECISIONS = json.loads((_FIXTURES / "write_operation_decisions.json").read_text(encoding="utf-8"))


def test_the_packaged_catalog_equals_the_bridge_one() -> None:
    assert _API_FILE.read_bytes() == _BRIDGE_FILE.read_bytes(), f"改目录后执行 cp {_BRIDGE_FILE} {_API_FILE}"


def test_closed_reasons() -> None:
    assert {row["by"] for row in ROWS} == {"u8", "sql"}
    for row in ROWS:
        reason = closed_reason(row["id"])
        if row.get("kept") or (row["by"] == "u8" and row["cases"]):
            assert reason is None, row["id"]
        else:
            assert reason is not None and ("SQL" if row["by"] == "sql" else "用例") in reason, row["id"]
    for unknown in ("", "vouchers/create", "vouchers/create:?", "vouchers/create:*", "vouchers/create:Sale_Order"):
        assert "没有这个编号" in str(closed_reason(unknown)), unknown


def test_every_vector_gives_its_ids() -> None:
    wrong = []
    for one in (*VECTORS["vectors"], *(row for row in DECISIONS["requests"] if "ids" in row)):
        found = operations_of("co:" + one["route"], one["body"])
        if len(found) != len(set(found)) or set(found) != set(one["ids"]):
            wrong.append((one, found))
    assert wrong == []


def test_the_main_operation_comes_first() -> None:
    bill_first = {"type": "ar_bill", "ids": [{"type": "sale_invoice", "id": 1}, {"type": "ar_bill", "id": 2}]}
    assert operations_of("co:arap/voucher", bill_first)[0] == "arap/voucher:ar_bill+mixed"
    joint = {"type": "sale_out", "reverify": True, "dispatch": {"id": 1}}
    assert operations_of("co:vouchers/update", joint)[0] == "vouchers/update:sale_out"


@pytest.mark.parametrize(
    ("route", "body"),
    (
        ("vouchers/update", {"type": "production_order+components"}),
        ("arap/voucher/delete", {"type": "AR", "flag": "AR"}),
        ("arap/voucher", {"type": ["sale_invoice"]}),
        ("arap/voucher", {"type": "sale_invoice", "ids": {"$ref": "a.ids"}}),
        ("periods/close", {"module": "gl", "action": "close", "through": {"$ref": "a.b"}}),
        ("arap/process/cancel", {"flag": "AR", "cancel_no": {"$ref": "a.b"}}),
        ("arap/process/voucher", {"flag": "AR", "cancel_nos": {"$ref": "a.b"}}),
        ("transactions", {"steps": {"$ref": "a.b"}}),
        ("transactions", {"steps": [{"path": "transactions", "body": {}}]}),
        ("no/such/route", {}),
    ),
)
def test_unreadable_parts_never_name_a_catalog_row(route: str, body: dict) -> None:
    assert any(closed_reason(ident) is not None and "?" in ident for ident in operations_of("co:" + route, body))


def test_audits_first() -> None:
    preview = {"type": "sale_invoice", "with_arap_verify": True}
    assert audits_first("co:arap/voucher", preview) is True
    assert audits_first("co:transactions", {"steps": [{"path": "arap/voucher", "body": preview}]}) is True
    assert audits_first("co:arap/voucher", {**preview, "with_arap_verify": False}) is False
    assert audits_first("co:arap/voucher/delete", preview) is False
