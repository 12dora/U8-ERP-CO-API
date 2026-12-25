"""参照请购单生单的 U8 取价（purchase-order-from-requisition-price）：打开「订单参照请购生单重新取价」、单价录入方式设为
供应商存货价格表，用本次新增的价格核对取价、调用方单价优先和手工录入时的拒绝；跑完改回两个选项并删掉价格。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec import po_app_price_sql as q
from co.e2e.casespec.close_more import _expect
from co.e2e.casespec.close_more_sql import PU_SEED_SQL
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import rowcount
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _guard, _Run
from co.e2e.casespec.vendor_price_adjust import _effect, _line, _made, _remove, _unique, _verify

_CREATE = "/v1/vouchers/create"
_GENERATE = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_KIND = "purchase_requisition"
_LOOKUP = ("bCopyCGQGDToCGDDReGetCost", "True")
_MODE = "cOtherCostEditMode"
_LIST = "取自供应商存货价格表价格"
_MANUAL = "手工录入"


def _set(run: _Run, name: str, value: str) -> None:
    _expect(rowcount(run.env, run.spec, q.option_set_sql(name, value)) == 1, f"改选项 {name} 应改 1 行")


def _requisition(run: _Run, pu: list[str], qty: int) -> list[int]:
    doc = run.made(_CREATE, {
        "type": _KIND, "head": {"cdepcode": pu[1], "ddate": run.env.today},
        "lines": [{"cinvcode": pu[4], "fquantity": qty}, {"cinvcode": pu[5], "fquantity": qty}],
    }, "新建不带单价的请购单")
    run.drop(_KIND, doc)
    run.ok(_VERIFY, {"type": _KIND, "id": doc, "action": "verify"}, "审核请购单")
    run.unverify(_KIND, doc)
    loaded = run.ok("/v1/vouchers/load", {"type": _KIND, "id": doc}, "读取请购单")
    return [doc] + [int(row["autoid"]) for row in loaded["lines"]]


def _ask(run: _Run, pu: list[str], ids: list[int], qty: int) -> dict:
    """第一行不给单价（由 U8 取），第二行给无税单价 7。"""
    doc, first, second = ids
    return {"type": "purchase_order", "id": doc,
            "head": {"cvencode": pu[0], "cptcode": pu[2], "dpodate": run.env.today},
            "lines": [{"source_line_id": first, "quantity": qty}, {"source_line_id": second, "quantity": qty, "iunitprice": 7}]}


def _generated(run: _Run, ask: dict) -> None:
    order = run.made(_GENERATE, ask, "按价格表取价生单")
    run.drop("purchase_order", order)
    got = [[Decimal(one) for one in row.split("|")] for row in run.cell(q.order_prices_sql(order)).split(";")]
    _expect([row[:1] for row in got] == [[Decimal(20)], [Decimal(7)]] and got[0][1] == Decimal("22.6"),
            f"订单单价应为价格表的 20（含税 22.6）和调用方的 7，实际 {got}")
    run.settle(1)


def _manual(run: _Run, ask: dict) -> None:
    _set(run, _MODE, _MANUAL)
    status, payload = run.send(_GENERATE, ask)
    if status == 200:
        run.drop("purchase_order", payload["id"])
    _expect((status, payload.get("field")) == (400, "lines.0.iunitprice"),
            f"手工录入时缺单价应 400，实际 {status} {payload.get('field')} {payload.get('message')}"[:220])


def _priced(run: _Run, pu: list[str], old: dict[str, str]) -> tuple[str, str]:
    qty = _unique() + 600000
    # 价格表方式下 U8 保存订单要求每行的供应商+存货在价格表中有记录，第二行也要有价。
    doc = _made(run, [_line(pu[0], pu[4], qty, 22.6), _line(pu[0], pu[5], qty, 33.9)], "新建取价用的调价单")
    prices = _effect(_verify(run, doc, "审核取价用的调价单"), ["added", "added"])
    try:
        ids = _requisition(run, pu, qty)
        _set(run, *_LOOKUP)
        _set(run, _MODE, _LIST)
        ask = _ask(run, pu, ids, qty)
        _generated(run, ask)
        _manual(run, ask)
    finally:
        for name, value in old.items():
            _set(run, name, value)
        _remove(run, prices)
    return "PASS", f"请购单 {ids[0]}：价格表取价、调用方单价优先、手工录入时拒绝"


def _body(run: _Run) -> tuple[str, str]:
    pu = run.pick(PU_SEED_SQL, 6)
    if pu is None:
        return "N/A", "缺少采购基础档案"
    old = {name: run.cell(q.option_sql(name)) for name in (_LOOKUP[0], _MODE)}
    if not all(old.values()):
        return "N/A", "账套没有取价选项"
    return _priced(run, pu, old)


def requisition_price(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


PO_APP_PRICE_OPS = {"requisition_price": requisition_price}


def po_app_price_cases() -> list[CaseSpec]:
    return [
        CaseSpec("purchase-order-from-requisition-price", "请购单生成采购订单时由 U8 按价格表取价", (),
                 (Step("custom", sql_name="requisition_price", id_from="none"),), True, optional=True,
                 tags=frozenset(("w:purchase_requisition", "w:purchase_order", "w:vendor_price_adjust")),
                 routes=(_CREATE, _GENERATE, _VERIFY, _DELETE), exclusive=True),
    ]
