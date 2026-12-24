"""单据表体行数上限同步测试与校验：桥 LineCap.Default == API DEFAULT_MAX_LINES == 客户端 VOUCHER_LINES_MAX；
采购手工结算 API LINES_MAX == 客户端 SETTLE_LINES_MAX == 桥 LineCap.Max（账套选项由桥检查，出厂值 400）。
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
    bridge = _REPO / "co" / "bridge" / "src" / "LineCap.cs"
    client = _REPO / "co" / "client" / "u8co_kinds.py"
    if not bridge.exists() or not client.exists():
        pytest.skip("没有桥或客户端源码")
    m_bridge = re.search(r"public const int Max\s*=\s*(\d+);", bridge.read_text(encoding="utf-8"))
    m_cli = re.search(r"SETTLE_LINES_MAX\s*=\s*(\d+)", client.read_text(encoding="utf-8"))
    assert m_bridge and m_cli
    assert SETTLE_LINES_MAX == int(m_bridge.group(1)) == int(m_cli.group(1)) == 2000


# 桥里按行数字面量（50 及以上）读库、但读的不是一张单据全部明细的地方；每个文件写明读的是什么、有几处。
_FIXED_READS = {
    "ArapCashItems.cs": (1, "现金流量项目来源设置"),
    "ArapProcListSql.cs": (1, "期间状态"),
    "ArapProcVoucherBad.cs": (2, "收款单审核行（多出一行即拒绝）、坏账参数"),
    "ArapProcVoucherDrop.cs": (1, "去重后的处理方式与期间"),
    "ArapProcVoucherNotes.cs": (1, "按处理号读票据处理行"),
    "ArapVoucherAcct.cs": (2, "科目设置"),
    "ArapZdSweep.cs": (1, "临时表清单"),
    "BomSql.cs": (1, "一个母件的版本"),
    "MoUpdateRestore.cs": (1, "生产订单子件"),
    "PositionAdjust.cs": (1, "对外读取，带 truncated"),
    "PuApp.cs": (1, "对外读取，带 truncated"),
    "ReturnsApplyDom.cs": (1, "一个发货行的未完成退货申请"),
    "SaleExtraRead.cs": (2, "表的列名"),
    "SaleOutLink.cs": (1, "一个发货行的出库行"),
    "SaleParityProfileSql.cs": (1, "表的列名"),
    "SalePinsCheck.cs": (1, "扩展自定义项的列"),
    "StockGenSale.cs": (1, "一张发货单的出库单"),
    "StockGenSaleExtra.cs": (1, "扩展自定义项的列"),
    "StockSnRead.cs": (1, "序列号"),
}
_DOC_FILES = re.compile(
    r"(Arap|Bom|Material|Mfg|Mo|PositionAdjust|Pu|Returns|Sale|So|SrcLess|Stock|Voucher)[A-Za-z0-9]*\.cs"
)


def _literal_limits(text: str) -> list[int]:
    """每个 Rows.Query(...) 的最后一个实参是数字字面量时取出；先去掉字符串内容，再按括号配对找到调用结尾。"""
    code = re.sub(r'"(?:\\.|[^"\\])*"', '""', text)
    limits = []
    for call in re.finditer(r"\bRows\.Query\(", code):
        depth, end = 1, call.end()
        while depth:
            depth += {"(": 1, ")": -1}.get(code[end], 0)
            end += 1
        last = re.search(r",\s*(\d+)\)$", code[call.start() : end])
        if last:
            limits.append(int(last.group(1)))
    return limits


def test_bridge_reads_document_lines_through_line_cap() -> None:
    """读一张单据的全部明细只用 LineCap.QueryLines；另写行数字面量会漏行，新增时先看是不是这一类。"""
    src = _REPO / "co" / "bridge" / "src"
    if not src.exists():
        pytest.skip("没有桥源码")
    found: dict[str, int] = {}
    for path in sorted(src.glob("*.cs")):
        if not _DOC_FILES.fullmatch(path.name):
            continue
        count = sum(limit >= 50 for limit in _literal_limits(path.read_text(encoding="utf-8")))
        if count:
            found[path.name] = count
    assert found == {name: count for name, (count, _) in _FIXED_READS.items()}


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
