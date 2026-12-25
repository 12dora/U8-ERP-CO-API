"""采购订单参照请购单（purchase-order-from-requisition）：两张请购单合成一张订单，改数量、删行、删单逐步核对累计订货数量。"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec import po_from_app_sql as q
from co.e2e.casespec.close_more import _expect, _two
from co.e2e.casespec.close_more_sql import PU_SEED_SQL
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _guard, _Run

_CREATE = "/v1/vouchers/create"
_GENERATE = "/v1/vouchers/generate"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_KIND = "purchase_requisition"


def _requisition(run: _Run, dep: str, items: tuple[str, str]) -> tuple[int, int, int]:
    doc = run.made(_CREATE, {
        "type": _KIND,
        "head": {"cdepcode": dep, "ddate": run.env.today},
        "lines": [{"cinvcode": inv, "fquantity": 10, "drequirdate": run.env.today} for inv in items],
    }, "新建请购单")
    run.drop(_KIND, doc)
    run.ok(_VERIFY, {"type": _KIND, "id": doc, "action": "verify"}, "审核请购单")
    run.unverify(_KIND, doc)
    return (doc, *_two(run, "PU_AppVouchs", "ID", "AutoID", doc))


def _line(source: int, quantity: int, price: int | None = 10) -> dict:
    row = {"source_line_id": source, "quantity": quantity}
    return row if price is None else {**row, "itaxprice": price}


def _received(run: _Run, lines: list[int], want: list[int], when: str) -> None:
    parts = run.pick(q.received_sql(lines), len(lines)) or []
    _expect([Decimal(one) for one in parts] == want, f"{when}：累计订货数量应为 {want}，实际 {parts}")


def _refuse(run: _Run, route: str, body: dict, want: tuple[int, str], what: str) -> None:
    status, payload = run.send(route, body)
    if route == _GENERATE and status == 200 and type(payload.get("id")) is int:
        run.drop("purchase_order", payload["id"])
    _expect((status, payload.get("code")) == want, f"{what}应为 {want}，实际 {status} {payload.get('code')} {payload.get('message')}"[:220])


def _refusals(run: _Run, head: dict, doc: int, line: int) -> None:
    ask = {"type": "purchase_order", "id": doc, "head": head}
    _refuse(run, _GENERATE, {**ask, "lines": [_line(line, 1, None)]}, (400, "bad_request"), "没有单价")
    _refuse(run, _GENERATE, {**ask, "lines": [_line(line, 100000)]}, (409, "u8_rejected"), "超请购数量")


def _body(run: _Run) -> tuple[str, str]:
    seed = run.pick(PU_SEED_SQL, 6)
    if seed is None:
        return "N/A", "缺少采购基础档案"
    ven, dep, ptype, _wh, i1, i2 = seed
    first, a1, a2 = _requisition(run, dep, (i1, i2))
    second, b1, b2 = _requisition(run, dep, (i1, i2))
    lines = [a1, a2, b1, b2]
    head = {"cvencode": ven, "cptcode": ptype, "dpodate": run.env.today}
    _refusals(run, head, first, a1)
    ask = {"type": "purchase_order", "head": head, "sources": [
        {"id": first, "lines": [_line(a1, 4), _line(a2, 5)]},
        {"id": second, "lines": [_line(b1, 1), _line(b2, 2)]},
    ]}
    dry = run.ok(_GENERATE, {**ask, "dry_run": True}, "参照请购单生成订单预演")
    _expect(dry.get("dry_run") is True and dry.get("mode") == "rollback", f"预演模式不符：{dry.get('mode')}")
    _received(run, lines, [0, 0, 0, 0], "预演后")
    made = run.ok(_GENERATE, ask, "两张请购单生成采购订单")
    order = made["id"]
    run.drop("purchase_order", order)
    _expect(made.get("source_ids") == [first, second] and made.get("lines") == 4, f"生单响应不符：{made}")
    _received(run, lines, [4, 5, 1, 2], "生成后")
    rows = [int(one) for one in run.pick(q.order_lines_sql(order), 4) or []]
    _expect(len(rows) == 4 and 0 not in rows, f"订单行的来源字段不符：{rows}")
    _refuse(run, _VERIFY, {"type": _KIND, "id": first, "action": "unverify"}, (409, "state_mismatch"), "已参照的请购单弃审")
    _edits(run, order, lines, rows)
    run.settle(1)
    _received(run, lines, [0, 0, 0, 0], "删除订单后")
    return "PASS", f"请购单 {first}、{second} 生成采购订单 {order}，改数量、删行、删单后累计订货数量回退"


def _edits(run: _Run, order: int, lines: list[int], rows: list[int]) -> None:
    ref = {"type": "purchase_order", "id": order}
    for quantity in (6, 3):
        run.ok(_UPDATE, {**ref, "lines": [{"op": "update", "line_id": rows[0], "iquantity": quantity}]}, "改订单数量")
        _received(run, lines, [quantity, 5, 1, 2], f"数量改为 {quantity} 后")
    run.ok(_UPDATE, {**ref, "lines": [{"op": "delete", "line_id": rows[3]}]}, "删除订单行")
    _received(run, lines, [3, 5, 1, 0], "删行后")


def po_from_requisition(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


PO_FROM_APP_OPS = {"po_from_requisition": po_from_requisition}


def po_from_app_cases() -> list[CaseSpec]:
    return [
        CaseSpec("purchase-order-from-requisition", "两张请购单生成采购订单：累计订货数量随生成、改数量、删行、删单变化", (),
                 (Step("custom", sql_name="po_from_requisition", id_from="none"),), True, optional=True,
                 tags=frozenset(("w:purchase_requisition", "w:purchase_order")),
                 routes=(_CREATE, _GENERATE, _UPDATE, _VERIFY, _DELETE)),
    ]
