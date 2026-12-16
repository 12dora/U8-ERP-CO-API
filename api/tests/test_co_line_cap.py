"""单据表体行数上限同步测试与校验：桥 LineCap.Default == API DEFAULT_MAX_LINES == 客户端 VOUCHER_LINES_MAX；
采购手工结算桥 PuSettleReq.LinesMax == API LINES_MAX == 客户端 SETTLE_LINES_MAX == 400。
不连接桥，不访问网络。"""

from __future__ import annotations

import re
from pathlib import Path

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_gen_transfer import check_transfer_gen
from u8co_api.co_line_cap import (
    DEFAULT_MAX_LINES,
    MAX_MAX_LINES,
    MIN_MAX_LINES,
    SOURCES_MAX,
    VOUCHER_LINES_MAX,
    parse_max_lines,
    warn_if_cap_differs,
)
from u8co_api.co_pu_settle_man import LINES_MAX as SETTLE_LINES_MAX

_REPO = Path(__file__).resolve().parents[2]


def test_line_cap_default_matches_bridge_and_client() -> None:
    bridge = _REPO / "co" / "bridge" / "src" / "LineCap.cs"
    client = _REPO / "co" / "client" / "u8co_kinds.py"
    if not bridge.exists() or not client.exists():
        pytest.skip("没有桥或客户端源码")
    m_def = re.search(r"public const int Default\s*=\s*(\d+);", bridge.read_text(encoding="utf-8"))
    m_min = re.search(r"public const int Min\s*=\s*(\d+);", bridge.read_text(encoding="utf-8"))
    m_max = re.search(r"public const int Max\s*=\s*(\d+);", bridge.read_text(encoding="utf-8"))
    m_cli = re.search(r"VOUCHER_LINES_MAX\s*=\s*(\d+)", client.read_text(encoding="utf-8"))
    assert m_def and m_min and m_max and m_cli
    assert DEFAULT_MAX_LINES == int(m_def.group(1)) == int(m_cli.group(1))
    assert MIN_MAX_LINES == int(m_min.group(1))
    assert MAX_MAX_LINES == int(m_max.group(1))


def test_purchase_settle_cap_matches_bridge_and_client() -> None:
    bridge = _REPO / "co" / "bridge" / "src" / "PuSettleReq.cs"
    client = _REPO / "co" / "client" / "u8co_kinds.py"
    if not bridge.exists() or not client.exists():
        pytest.skip("没有桥或客户端源码")
    m_bridge = re.search(r"LinesMax\s*=\s*(\d+);", bridge.read_text(encoding="utf-8"))
    m_cli = re.search(r"SETTLE_LINES_MAX\s*=\s*(\d+)", client.read_text(encoding="utf-8"))
    assert m_bridge and m_cli
    assert SETTLE_LINES_MAX == int(m_bridge.group(1)) == int(m_cli.group(1)) == 400


def test_parse_max_lines_validates_strictly() -> None:
    assert parse_max_lines("") == DEFAULT_MAX_LINES
    assert parse_max_lines("  ") == DEFAULT_MAX_LINES
    assert parse_max_lines("1") == 1
    assert parse_max_lines("500") == 500
    assert parse_max_lines("2000") == 2000
    for bad in ("0", "-1", "2001", "abc", "500.5"):
        with pytest.raises(SystemExit):
            parse_max_lines(bad)


def test_transfer_gen_uses_voucher_line_cap() -> None:
    ok_lines = [{"source_line_id": i, "quantity": 1} for i in range(1, VOUCHER_LINES_MAX + 1)]
    check_transfer_gen(None, ok_lines)
    with pytest.raises(ValueError, match=str(VOUCHER_LINES_MAX)):
        check_transfer_gen(None, [*ok_lines, {"source_line_id": VOUCHER_LINES_MAX + 1, "quantity": 1}])


def test_bridge_wait_strictly_below_api_min_timeout() -> None:
    """桥写等待 HttpWaitMs（75 秒）必须严格小于 API 最低 bridge_timeout（80 秒），避免 504 结果未知。"""
    work_item = _REPO / "co" / "bridge" / "src" / "WorkItem.cs"
    line_cap = _REPO / "co" / "bridge" / "src" / "LineCap.cs"
    if not work_item.exists() or not line_cap.exists():
        pytest.skip("没有桥源码")
    from u8co_api.config import _limits_ok

    m_wait = re.search(r"public const int HttpWaitMs\s*=\s*(\d+);", work_item.read_text(encoding="utf-8"))
    m_api = re.search(r"public const int ApiMinTimeoutMs\s*=\s*(\d+);", line_cap.read_text(encoding="utf-8"))
    assert m_wait and m_api
    bridge_wait_ms = int(m_wait.group(1))
    api_min_ms = int(m_api.group(1))
    assert bridge_wait_ms == 75000
    assert api_min_ms == 80000
    assert bridge_wait_ms < api_min_ms
    assert _limits_ok(api_min_ms // 1000, 1, 1, 1)
    assert not _limits_ok(api_min_ms // 1000 - 1, 1, 1, 1)


def test_sale_invoice_sources_keeps_its_own_cap() -> None:
    fake = FakeBridge()
    sources_over = [{"id": i, "lines": [{"source_line_id": i, "quantity": 1}]} for i in range(1, SOURCES_MAX + 2)]
    resp = _client(fake).post(
        "/v1/co/vouchers/generate",
        json=_auth(type="sale_invoice", sources=sources_over),
    )
    assert resp.status_code == 400
    assert fake.calls == []


def test_warn_if_cap_differs_logs_only_on_mismatch(caplog) -> None:
    class _StubBridge:
        def __init__(self, payload):
            self._payload = payload

        def meta(self, timeout=None):
            if isinstance(self._payload, Exception):
                raise self._payload
            return self._payload

    caplog.set_level("WARNING", logger="u8co.api")
    assert not warn_if_cap_differs(_StubBridge({"features": {"max_lines": 500}}), api_cap=500)
    assert caplog.records == []
    assert warn_if_cap_differs(_StubBridge({"features": {"max_lines": 800}}), api_cap=500)
    assert any("500" in rec.message and "800" in rec.message for rec in caplog.records)
    caplog.clear()
    assert not warn_if_cap_differs(_StubBridge(RuntimeError("down")), api_cap=500)
    assert caplog.records == []
