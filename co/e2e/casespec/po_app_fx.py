"""请购单的外币行、销售订单行需求跟踪（purchase-requisition-currency-link）：改币种、汇率、跟踪后核对落库，生单带表头自定义项。

需求跟踪要求存货按订单行跟踪：用例临时打开所用存货的订单跟踪，跑完改回。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.account_values import fx_currency, home_currency
from co.e2e.casespec import po_app_fx_sql as q
from co.e2e.casespec.close_more import _expect
from co.e2e.casespec.close_more_sql import PU_SEED_SQL, SA_SEED_SQL
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import rowcount
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _guard, _Run

_CREATE = "/v1/vouchers/create"
_GENERATE = "/v1/vouchers/generate"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_KIND = "purchase_requisition"
_RATE = 7
_DEFINE = "文本A"
_MISSING_LINE = 2147483000
_NO_CURRENCY = "无此币种"


def _order(run: _Run, seed: list[str]) -> int:
    cus, dep, st, _wh, inv, _other = seed
    so = run.made(_CREATE, {
        "type": "sale_order",
        "head": {"ccuscode": cus, "cdepcode": dep, "cstcode": st, "ddate": run.env.today},
        "lines": [{"cinvcode": inv, "iquantity": 2, "itaxunitprice": 10, "dpredate": run.env.today}],
    }, "新建销售订单")
    run.drop("sale_order", so)
    run.ok(_VERIFY, {"type": "sale_order", "id": so, "action": "verify"}, "审核销售订单")
    run.unverify("sale_order", so)
    return int(run.cell(q.order_line_sql(so)) or 0)


def _money(run: _Run, line: int, fx: tuple[str, int], qty: int, when: str) -> None:
    currency, rate = fx
    parts = run.pick(q.money_sql(line), 4) or []
    _expect(len(parts) == 4, f"{when}：读不到请购单行")
    want = [Decimal(rate), Decimal("11.3") * qty, Decimal("11.3") * qty * rate]
    got = [Decimal(one) for one in parts[1:]]
    _expect(parts[0] == currency and got == want, f"{when}：应为 {currency} {want}，实际 {parts}")


def _link(run: _Run, line: int, order_line: int, when: str) -> None:
    got = run.cell(q.link_sql(line))
    want = run.cell(q.want_link_sql(order_line)) if order_line else "0|||"
    _expect(got == want, f"{when}：需求跟踪应为 {want}，实际 {got}")


def _refuse(run: _Run, body: dict, status: int, field: str, what: str) -> None:
    got, payload = run.send(_UPDATE, body)
    _expect(got == status and str(payload.get("field") or "").endswith(field),
            f"{what}应为 {status} {field}，实际 {got} {payload.get('field')} {payload.get('message')}"[:220])


def _change(run: _Run, doc: int, line: int, fields: dict, what: str) -> None:
    run.ok(_UPDATE, {"type": _KIND, "id": doc, "lines": [{"op": "update", "line_id": line, **fields}]}, what)


def _currency(run: _Run, doc: int, line: int) -> str:
    home, fx = home_currency(run.env.bag), fx_currency(run.env.bag)
    if not fx:
        return "账套没有外币，跳过外币行"
    ref = {"type": _KIND, "id": doc}
    _refuse(run, {**ref, "lines": [{"op": "update", "line_id": line, "cexch_name": fx}]}, 400, "iexchrate", "外币没给汇率")
    _refuse(run, {**ref, "lines": [{"op": "update", "line_id": line, "cexch_name": _NO_CURRENCY, "iexchrate": _RATE}]},
            400, "cexch_name", "币种档案里没有的币种")
    _change(run, doc, line, {"cexch_name": fx, "iexchrate": _RATE}, "改为外币")
    _money(run, line, (fx, _RATE), 10, "改为外币后")
    _change(run, doc, line, {"fquantity": 20}, "外币行改数量")
    _money(run, line, (fx, _RATE), 20, "外币行改数量后")
    _change(run, doc, line, {"cexch_name": home, "fquantity": 10}, "改回本位币")
    _money(run, line, (home, 1), 10, "改回本位币后")
    return "外币行往返"


def _generate(run: _Run, pu: list[str], doc: int, line: int, order_line: int) -> None:
    ven, _dep, ptype, *_rest = pu
    made = run.ok(_GENERATE, {
        "type": "purchase_order", "id": doc, "head": {"cvencode": ven, "cptcode": ptype, "dpodate": run.env.today},
        "lines": [{"source_line_id": line, "quantity": 1, "itaxprice": 11.3}],
    }, "请购单生成采购订单")
    order = made["id"]
    run.drop("purchase_order", order)
    got = run.cell(q.order_head_sql(order))
    _expect(got == f"{_DEFINE}|1|{order_line}", f"订单的表头自定义项或需求跟踪不符：{got}")


def _untracked(run: _Run, pu: list[str], order_line: int) -> None:
    body = {"type": _KIND, "head": {"cdepcode": pu[1], "ddate": run.env.today},
            "lines": [{"cinvcode": pu[4], "fquantity": 1, "sodid": order_line}]}
    status, payload = run.send(_CREATE, body)
    if status == 200:
        run.drop(_KIND, payload["id"])
    _expect((status, payload.get("code")) == (409, "u8_rejected"),
            f"不做订单跟踪的存货应由 U8 拒绝，实际 {status} {payload.get('message')}"[:220])


def _by_number(run: _Run, pu: list[str], order_line: int) -> str:
    """按订单号跟踪（sotype=5）：只有需求跟踪方式为订单号的存货放行。"""
    inv = pu[4]
    code = run.cell(q.order_code_sql(order_line))
    body = {"type": _KIND, "head": {"cdepcode": pu[1], "ddate": run.env.today},
            "lines": [{"cinvcode": inv, "fquantity": 2, "sotype": 5, "sodid": code}]}
    status, payload = run.send(_CREATE, body)
    if status == 200:
        run.drop(_KIND, payload["id"])
    _expect((status, payload.get("code")) == (409, "u8_rejected"),
            f"按订单行跟踪的存货按订单号跟踪应由 U8 拒绝，实际 {status} {payload.get('message')}"[:220])
    was = run.cell(q.style_sql(inv))
    if not was:
        return "存货没有子表行，按订单号跟踪未测"
    _expect(rowcount(run.env, run.spec, q.style_set_sql(inv, "1")) == 1, "改需求跟踪方式应改 1 行")
    try:
        return _numbered(run, pu, body, code)
    finally:
        rowcount(run.env, run.spec, q.style_set_sql(inv, was))


def _numbered(run: _Run, pu: list[str], body: dict, code: str) -> str:
    doc = run.made(_CREATE, body, "新建按订单号跟踪的请购单")
    run.drop(_KIND, doc)
    line = int(run.cell(q.line_sql(doc, 1)))
    want = f"5|{code}|{code}|"
    got = run.cell(q.link_sql(line))
    _expect(got == want, f"按订单号跟踪落库应为 {want}，实际 {got}")
    _change(run, doc, line, {"fquantity": 3}, "按订单号跟踪行改数量")
    _change(run, doc, line, {"sodid": ""}, "去掉按订单号跟踪")
    _link(run, line, 0, "去掉后")
    _change(run, doc, line, {"sotype": 5, "sodid": code}, "重新按订单号跟踪")
    got = run.cell(q.link_sql(line))
    _expect(got == want, f"重新跟踪落库应为 {want}，实际 {got}")
    run.ok(_VERIFY, {"type": _KIND, "id": doc, "action": "verify"}, "审核请购单")
    run.unverify(_KIND, doc)
    ven, _dep, ptype, *_rest = pu
    order = run.ok(_GENERATE, {
        "type": "purchase_order", "id": doc, "head": {"cvencode": ven, "cptcode": ptype, "dpodate": run.env.today},
        "lines": [{"source_line_id": line, "quantity": 1, "itaxprice": 11.3}],
    }, "按订单号跟踪的请购单生成采购订单")["id"]
    run.drop("purchase_order", order)
    got = run.cell(q.order_head_sql(order))
    _expect(got.endswith(f"|5|{code}"), f"订单没有带出按订单号跟踪：{got}")
    run.settle(3)
    return "按订单号跟踪增删、生单"


def _body(run: _Run) -> tuple[str, str]:
    pu = run.pick(PU_SEED_SQL, 6)
    sa = run.pick(SA_SEED_SQL, 6)
    inv = run.cell(q.tracked_seed_sql(pu[5])) if pu else ""
    if pu is None or sa is None or not inv:
        return "N/A", "缺少采购、销售基础档案或可按订单行跟踪的存货"
    pu = [*pu[:4], inv, pu[5]]
    order_line = _order(run, sa)
    was = run.cell(q.track_sql(inv))
    if was == "1":
        return _linked(run, pu, order_line)
    _untracked(run, pu, order_line)
    _expect(rowcount(run.env, run.spec, q.track_set_sql(inv, "1")) == 1, "打开订单跟踪应改 1 行")
    try:
        return _linked(run, pu, order_line)
    finally:
        rowcount(run.env, run.spec, q.track_set_sql(inv, was))


def _linked(run: _Run, pu: list[str], order_line: int) -> tuple[str, str]:
    price = {"fquantity": 10, "ioritaxcost": 11.3, "ipertaxrate": 13}
    doc = run.made(_CREATE, {
        "type": _KIND,
        "head": {"cdepcode": pu[1], "ddate": run.env.today, "cdefine1": _DEFINE},
        "lines": [{"cinvcode": pu[4], **price, "sodid": order_line}, {"cinvcode": pu[5], **price}],
    }, "新建带需求跟踪的请购单")
    run.drop(_KIND, doc)
    first, second = int(run.cell(q.line_sql(doc, 1))), int(run.cell(q.line_sql(doc, 2)))
    _link(run, first, order_line, "新增后")
    _money(run, second, (home_currency(run.env.bag), 1), 10, "新增后")
    ref = {"type": _KIND, "id": doc}
    _refuse(run, {**ref, "lines": [{"op": "update", "line_id": second, "sodid": _MISSING_LINE}]}, 400, "sodid", "订单行不存在")
    _change(run, doc, first, {"sodid": ""}, "去掉需求跟踪")
    _link(run, first, 0, "去掉后")
    _change(run, doc, first, {"sodid": order_line}, "重新跟踪")
    _link(run, first, order_line, "重新跟踪后")
    _change(run, doc, first, {"fquantity": 10}, "跟踪行改数量")
    _link(run, first, order_line, "跟踪行改数量后")
    note = _currency(run, doc, second)
    run.ok(_VERIFY, {"type": _KIND, "id": doc, "action": "verify"}, "审核请购单")
    run.unverify(_KIND, doc)
    _generate(run, pu, doc, first, order_line)
    number = _by_number(run, pu, order_line)
    return "PASS", f"请购单 {doc}：需求跟踪增删、{note}、生单带表头自定义项；{number}"


def requisition_link(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


PO_APP_FX_OPS = {"requisition_link": requisition_link}


def po_app_fx_cases() -> list[CaseSpec]:
    return [
        CaseSpec("purchase-requisition-currency-link", "请购单外币行、按销售订单行需求跟踪，生单带表头自定义项", (),
                 (Step("custom", sql_name="requisition_link", id_from="none"),), True, optional=True,
                 tags=frozenset(("w:purchase_requisition", "w:purchase_order")),
                 routes=(_CREATE, _GENERATE, _UPDATE, _VERIFY, _DELETE), exclusive=True),
    ]
