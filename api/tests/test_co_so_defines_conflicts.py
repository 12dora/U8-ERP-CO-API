"""销售订单整链连带冲突：错误明细与重试提示经 API 返回调用方。"""

import json

from tests.test_co_gate import _client
from tests.test_co_so_defines import _PATH, _SNAP_A, _SoBridge, _two
from u8co_api.co_bridge import to_api_error


def test_cascade_incomplete_and_mismatch_details_reach_the_caller() -> None:
    blocked = [{"type": "dispatch", "id": 11, "code": "FH0001", "reason": "locked"}]
    fake = _SoBridge()
    fake.error = to_api_error(409, {"ok": False, "code": "cascade_incomplete", "message": "全量连带失败", "detail": {"blocked": blocked}})
    denied = _client(fake).post(_PATH, json=_two(cascade=True, cascade_mode="all_or_nothing"))
    assert denied.status_code == 409
    wire = denied.json()["error"]
    assert (wire["code"], wire["retryable"]) == ("cascade_incomplete", False)
    assert wire["detail"] == {"blocked": blocked}
    assert "detail.blocked" in wire["hint"]

    mismatches = [{"type": "dispatch", "id": 11, "code": "FH0001", "column": "cdefine1", "current": "异值", "expected": ""}]
    fake.error = to_api_error(409, {"ok": False, "code": "cascade_mismatch", "message": "全量连带失败", "detail": {"mismatches": mismatches}})
    denied = _client(fake).post(_PATH, json=_two(cascade=True, cascade_mode="all_or_nothing"))
    assert denied.status_code == 409
    wire = denied.json()["error"]
    assert (wire["code"], wire["retryable"]) == ("cascade_mismatch", False)
    assert wire["detail"] == {"mismatches": mismatches}
    assert "detail.mismatches" in wire["hint"]


def test_cascade_incomplete_200_max_length_blockers_reach_caller() -> None:
    blocked = [
        {"type": "sale_invoice", "id": 2147483647 - idx, "code": "甲" * 30, "reason": "mixed_sources"}
        for idx in range(200)
    ]
    assert len(json.dumps({"blocked": blocked}, ensure_ascii=False).encode("utf-8")) > 32768
    fake = _SoBridge()
    fake.error = to_api_error(
        409,
        {"ok": False, "code": "cascade_incomplete", "message": "全量连带失败", "detail": {"blocked": blocked}},
    )
    denied = _client(fake).post(_PATH, json=_two(cascade=True, cascade_mode="all_or_nothing"))
    assert denied.status_code == 409
    wire = denied.json()["error"]
    assert wire["code"] == "cascade_incomplete"
    assert wire["detail"] == {"blocked": blocked}


def test_cascade_changed_detail_and_hint_reach_the_caller() -> None:
    detail = {"expected": _SNAP_A, "current": "b" * 64}
    fake = _SoBridge()
    fake.error = to_api_error(409, {"ok": False, "code": "cascade_changed", "message": "下游集合已变化", "detail": detail})
    denied = _client(fake).post(_PATH, json=_two(cascade=True, cascade_mode="all_or_nothing", cascade_snapshot=_SNAP_A))
    assert denied.status_code == 409
    wire = denied.json()["error"]
    assert (wire["code"], wire["retryable"]) == ("cascade_changed", False)
    assert wire["detail"] == detail
    assert "dry_run" in wire["hint"]
