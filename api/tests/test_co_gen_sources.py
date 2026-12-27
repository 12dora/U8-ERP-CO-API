"""多来源生单声明：桥与 API 共用同一份夹具；通用限制与未声明目标的拒绝。"""

from __future__ import annotations

import json
import re
from pathlib import Path

import pytest

from u8co_api.co_gen_sources import (
    GEN_SOURCE_TARGETS,
    SOURCE_TITLES,
    CoGenSource,
    GenTarget,
    allows_negative,
    check_gen_sources,
)
from u8co_api.co_models_gen_row import check_gen_row
from u8co_api.errors import FieldValueError

_ROOT = Path(__file__).resolve().parents[2]
_TABLE = json.loads((_ROOT / "co/client/tests/fixtures/gen_sources.json").read_text(encoding="utf-8"))
_FIELDS = {"sources": "Sources", "gated": "GatedSources", "signed": "SignedSources"}


def _bridge_table() -> dict[str, dict[str, object]]:
    text = (_ROOT / "co/bridge/src/GenSourceTargets.cs").read_text(encoding="utf-8")
    out: dict[str, dict[str, object]] = {}
    for block in text.split("static GenSourceTarget ")[1:]:
        kind = re.search(r'target\.Kind = "([a-z_]+)";', block)
        if kind is None:
            continue
        out[kind.group(1)] = {"signed_single": "target.SignedSingle = false;" not in block}
        for key, name in _FIELDS.items():
            found = re.search(rf"target\.{name} = new string\[\] \{{([^}}]*)\}};", block)
            out[kind.group(1)][key] = re.findall(r'"([a-z_]+)"', found.group(1)) if found else []
    return out


def _api_table() -> dict[str, dict[str, object]]:
    return {
        kind: {"signed_single": one.signed_single, **{key: list(getattr(one, key)) for key in _FIELDS}}
        for kind, one in GEN_SOURCE_TARGETS.items()
    }


def test_tables_match_fixture() -> None:
    assert _api_table() == _TABLE
    assert _bridge_table() == _TABLE


def _sources(*ids: int, quantity: int = 1) -> list[CoGenSource]:
    return [CoGenSource(id=one, lines=[{"source_line_id": one, "quantity": quantity}]) for one in ids]


def _no_row(_row: dict, _seen: set[int]) -> None:
    return None


def test_purchase_order_from_requisitions() -> None:
    head = {"cVenCode": "S900001"}
    ask = ("purchase_order", "purchase_requisition")
    check_gen_sources(*ask, (None, None, head), _sources(1, 2), _no_row)
    with pytest.raises(ValueError, match="必须填写供应商"):
        check_gen_sources(*ask, (None, None, None), _sources(1), _no_row)
    bad = [CoGenSource(id=1, lines=[{"source_line_id": 1, "quantity": 1, "cFree1": "x"}])]
    with pytest.raises(ValueError, match="不能设置字段 cFree1"):
        check_gen_sources(*ask, (None, None, head), bad, _no_row)
    wrong = [
        CoGenSource(id=1, lines=[{"source_line_id": 1, "quantity": 1}]),
        CoGenSource(id=2, lines=[{"source_line_id": 2, "quantity": 0}]),
    ]
    with pytest.raises(FieldValueError) as caught:
        check_gen_sources(*ask, (None, None, head), wrong, check_gen_row)
    assert caught.value.field == "sources.1.lines.0.quantity"


def test_undeclared_target_is_refused() -> None:
    with pytest.raises(ValueError, match="type=sale_order 不支持多来源生单"):
        check_gen_sources("sale_order", "sale_quote", (None, None), _sources(1), _no_row)


def test_dispatch_from_orders() -> None:
    ask = ("dispatch", "sale_order")
    check_gen_sources(*ask, (None, None, {"cAddCode": "01"}), _sources(1, 2), check_gen_row)
    assert not allows_negative(*ask, multi=True)
    with pytest.raises(ValueError, match="sources 只用于参照销售订单生成发货单"):
        check_gen_sources("dispatch", "sale_invoice", (None, None, None), _sources(1), _no_row)
    bad = [
        ({"source_line_id": 2, "quantity": -1}, "sources.1.lines.0.quantity"),
        ({"source_line_id": 1, "quantity": 1}, "sources.1.lines.0"),
        ({"source_line_id": 2, "quantity": 1, "cbdefine1": True}, "sources.1.lines.0.cbdefine1"),
    ]
    for row, field in bad:
        with pytest.raises(FieldValueError) as caught:
            check_gen_sources(*ask, (None, None, None), [*_sources(1), CoGenSource(id=2, lines=[row])], check_gen_row)
        assert caught.value.field.startswith(field)
    with pytest.raises(FieldValueError) as caught:
        check_gen_sources(*ask, (None, None, {"caddcode": 1}), _sources(1, 2), check_gen_row)
    assert caught.value.field == "head.caddcode"


def test_declared_target_works(monkeypatch: pytest.MonkeyPatch) -> None:
    seen: list[tuple[str, int]] = []
    target = GenTarget(title="销售订单", sources=("sale_quote",), check=lambda s, _h, rows, _r: seen.append((s, len(rows))))
    monkeypatch.setitem(GEN_SOURCE_TARGETS, "sale_order", target)
    monkeypatch.setitem(SOURCE_TITLES, "sale_quote", "销售报价单")
    check_gen_sources("sale_order", "sale_quote", (None, None), _sources(1, 2), _no_row)
    assert seen == [("sale_quote", 2)]
    assert not allows_negative("sale_order", "sale_quote")
    with pytest.raises(ValueError, match="sources 只用于参照销售报价单生成销售订单"):
        check_gen_sources("sale_order", "dispatch", (None, None), _sources(1), _no_row)
    with pytest.raises(ValueError, match="来源单据重复"):
        check_gen_sources("sale_order", "sale_quote", (None, None), _sources(1, 1), _no_row)
    with pytest.raises(ValueError, match="不能与 id、lines 同时给出"):
        check_gen_sources("sale_order", "sale_quote", (9, None), _sources(1), _no_row)


@pytest.mark.parametrize(
    "switch, usage",
    [
        ("false", "参照发货单生成销售发票（type=sale_invoice，source_type 省略或 dispatch）"),
        ("true", "参照发货单或退货单生成销售发票（type=sale_invoice，source_type 省略、dispatch 或 sale_return）"),
    ],
)
def test_sale_invoice_usage_follows_switch(monkeypatch: pytest.MonkeyPatch, switch: str, usage: str) -> None:
    monkeypatch.setenv("U8CO_ALLOW_MIXED_RETURN_INVOICES", switch)
    with pytest.raises(ValueError, match=re.escape("sources 只用于" + usage)):
        check_gen_sources("sale_invoice", "sale_invoice", (None, None), _sources(1), _no_row)
    assert allows_negative("sale_invoice", "dispatch") is (switch == "true")
    assert not allows_negative("sale_invoice", "sale_return")


def _strict_row(row: dict, seen: set[int]) -> None:
    if row["source_line_id"] in seen:
        raise ValueError("source_line_id 重复")
    seen.add(row["source_line_id"])


def test_purchase_invoice_sources() -> None:
    head = {"cPBVCode": "X1"}
    check_gen_sources("purchase_invoice", "purchase_in", (None, None, head), _sources(1, 2), _strict_row)
    check_gen_sources("purchase_invoice", "purchase_order", (None, None, {**head, "red": True}), _sources(1, 2), _strict_row)
    assert allows_negative("purchase_invoice", "purchase_in", multi=True)
    assert not allows_negative("purchase_invoice", "purchase_in")  # 单张来源没有可混合的红字
    for field in ("cPBVBillType", "dPBVDate"):
        with pytest.raises(ValueError, match=field):
            check_gen_sources("purchase_invoice", "purchase_in", (None, None, {**head, field: ""}), _sources(1), _strict_row)
    assert not allows_negative("purchase_invoice", "purchase_order")
    with pytest.raises(ValueError, match="cPBVCode 必填"):
        check_gen_sources("purchase_invoice", "purchase_in", (None, None, None), _sources(1), _strict_row)
    with pytest.raises(ValueError, match="不能设置字段 red"):
        check_gen_sources("purchase_invoice", "purchase_in", (None, None, {**head, "red": True}), _sources(1), _strict_row)
    same = [CoGenSource(id=one, lines=[{"source_line_id": 9, "quantity": 1}]) for one in (1, 2)]
    with pytest.raises(ValueError, match="source_line_id 重复"):
        check_gen_sources("purchase_invoice", "purchase_in", (None, None, head), same, _strict_row)
    with pytest.raises(ValueError, match="sources 只用于参照采购入库单或采购订单生成采购发票"):
        check_gen_sources("purchase_invoice", "arrival", (None, None, head), _sources(1), _strict_row)
