"""退货红字、外币、不良品处理单来源的采购入库单：多张来源合成一张与未审核修改，全程自建自删。

purchase-in-multi-return：2 张订单 → 2 张到货单 → 入库并审核 → 各生成并审核一张采购退货单（各退 2 个）→ 参照两张退货单生成一张红字入库（各 1 个，
  表头到货单号为空、每行指向自己的退货行）→ 改第一行为 2 个并改单价、备注，超过退货数量 409 → 删第二行 → 新增第二张退货单的行 → 删除；
  再参照一张退货单生成，修改时加入另一张的行 → 删除，
  每一步核对两张退货单行的合格入库数量。
purchase-in-foreign-edit：外币采购订单（汇率 7）→ 生成入库 3 个 → 改数量 2、原币单价 5 → 改本币单价 14 → 改税率，核对原币、本币金额 → 删除。
purchase-in-multi-reject：两张来料检验单各生成并审核一张不良品处理单（流程 2）→ 合成一张入库 → 改备注和自定义项，改数量、删行 400
  → 删除，每一步核对处理单行的已入库标记 BFLAG。挑不到档案、没有发布检验单审批流或处理单受审批流控制时 N/A。
"""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import replace
from decimal import Decimal

from co.e2e.casespec import pu_receipt_edit_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_arrival_in import _seed
from co.e2e.casespec.pu_multi_source import _arrivals, _made, _multi_body
from co.e2e.casespec.pu_settle_manual import _expect, _gen_body, _made_verified, _order
from co.e2e.casespec.qm_chain import _made_incoming
from co.e2e.casespec.qm_merge import _refused
from co.e2e.casespec.qm_merge_reject_sql import check_inv_sql
from co.e2e.casespec.qm_reject import INCOMING, Pick, body, choices, state
from co.e2e.casespec.qm_reject_sql import reject_in_state_sql, reject_line_sql, reject_wh_sql
from co.e2e.casespec.qm_wf_cycles import _not_ready
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_MEMO = "DEMO-001"
_FLOW = replace(INCOMING, flow=2)
_RATE = 7


def _edit(doc: int, *lines: dict, **head: str) -> dict:
    made: dict = {"type": "purchase_in", "id": doc, "lines": list(lines)}
    if head:
        made["head"] = head
    return made


def _line(line: int, **fields: object) -> dict:
    return {"op": "update", "line_id": line, **fields}


def _refuse_edit(run: _Run, request: dict, want: tuple[int, str], what: str) -> None:
    status, payload = run.send(_UPDATE, request)
    got = (status, payload.get("code"))
    _expect(got == want, f"{what}应 {want}，实际 {got} {payload.get('message')}")


def _rows(run: _Run, doc: int) -> list[list[str]]:
    rows = [cell.split("|") for cell in run.cells(q.receipt_lines_sql(doc))]
    if not rows or any(len(row) != q.LINE_COLS for row in rows):
        raise _Fail(f"回读不到入库单 {doc} 的表体")
    return rows


def _head(run: _Run, doc: int) -> list[str]:
    return run.pick(q.receipt_head_sql(doc), 4) or []


# ---- 多张采购退货单 ----


def _valid(run: _Run, returns: list[int], want: list[str], when: str) -> None:
    got = [(run.pick(q.return_line_sql(doc), 2) or ["", ""])[1] for doc in returns]
    _expect(got == want, f"{when}退货行合格入库数量应为 {want}，实际 {got}")


def _add_return_line(run: _Run, pin: int, line: int, when: str) -> None:
    """修改时参照另一张退货单新增一行：写成负数，表头到货单号为空。"""
    run.ok(_UPDATE, _edit(pin, {"op": "add", "source_line_id": line, "iquantity": 1, "ioricost": 4}), when)
    rows = _rows(run, pin)
    _expect(rows[-1][1:5] == [str(line), "-1.00", "4.00", "-4.00"], f"{when}：新增的行应为负数量、负金额，实际 {rows[-1]}")
    _expect(_head(run, pin)[:2] == ["1", "-"], f"{when}：表头到货单号应为空，实际 {_head(run, pin)}")


def _return_added(run: _Run, wh: str, returns: list[int], lines: list[int]) -> None:
    """参照一张退货单生成，修改时加入另一张的行，再删除。"""
    request = {**_gen_body("purchase_in", returns[0], lines[0], 1, {"cWhCode": wh}), "source_type": "purchase_return"}
    pin = run.made(_GEN, request, "参照一张采购退货单生成红字入库")
    run.drop("purchase_in", pin)
    _add_return_line(run, pin, lines[1], "新增第二张退货单的行")
    _valid(run, returns, ["-1.00", "-1.00"], "新增第二张退货单后")
    run.settle(1)
    _valid(run, returns, ["0.00", "0.00"], "再次删除后")


def _return_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    _orders, parts = _arrivals(run, seed)
    for arr, line, _qty in parts:
        _made_verified(run, _GEN, {**_gen_body("purchase_in", arr, line, 2, {"cWhCode": seed.wh}), "source_type": "arrival"}, "参照到货单生成采购入库")
    returns = [
        _made_verified(run, _GEN, {**_gen_body("purchase_return", arr, line, 2, {"cWhCode": seed.wh}), "source_type": "arrival"}, "生成采购退货单")
        for arr, line, _qty in parts
    ]
    lines = [int((run.pick(q.return_line_sql(doc), 2) or ["0"])[0]) for doc in returns]
    request = _multi_body("purchase_in", "purchase_return", seed.wh, [(doc, line, 1) for doc, line in zip(returns, lines, strict=True)])
    pin = _made(run, request, "参照两张采购退货单生成红字入库")
    rows = _rows(run, pin)
    _expect([row[1:3] for row in rows] == [[str(line), "-1.00"] for line in lines], f"红字入库行应各指自己的退货行，实际 {rows}")
    _expect(_head(run, pin)[:2] == ["1", "-"], f"表头应为红字、到货单号为空，实际 {_head(run, pin)}")
    _valid(run, returns, ["-1.00", "-1.00"], "生成后")
    first, second = int(rows[0][0]), int(rows[1][0])
    run.ok(_UPDATE, _edit(pin, _line(first, iquantity=2, ioricost=3, cbmemo=_MEMO), cmemo=_MEMO), "修改红字入库的数量、单价和备注")
    changed = _rows(run, pin)[0]
    _expect(changed[2:5] == ["-2.00", "3.00", "-6.00"] and changed[6:8] == ["3.00", "-6.00"], f"改后金额应为负、单价为正，实际 {changed}")
    _expect(_head(run, pin)[3:] == [_MEMO], "表头备注没有改")
    _valid(run, returns, ["-2.00", "-1.00"], "加量后")
    _refuse_edit(run, _edit(pin, _line(first, iquantity=3)), (409, "state_mismatch"), "超过退货数量")
    _refuse_edit(run, _edit(pin, {"op": "add", "source_line_id": lines[0], "iquantity": 1}), (409, "state_mismatch"), "新增行超过退货数量")
    # 一次请求里减一行、参照同一退货行加一行：退货行合计不变，不算超量。
    move = _edit(pin, _line(first, iquantity=1), {"op": "add", "source_line_id": lines[0], "iquantity": 1})
    run.ok(_UPDATE, move, "减量并参照同一退货行加行")
    _valid(run, returns, ["-2.00", "-1.00"], "拆成两行后")
    added = int(_rows(run, pin)[-1][0])
    run.ok(_UPDATE, _edit(pin, *({"op": "delete", "line_id": row} for row in (added, second))), "删两行")
    _valid(run, returns, ["-1.00", "0.00"], "减量、删行后")
    _add_return_line(run, pin, lines[1], "重新新增第二张退货单的行")
    _valid(run, returns, ["-1.00", "-1.00"], "新增行后")
    run.settle(1)
    _valid(run, returns, ["0.00", "0.00"], "删除后")
    _return_added(run, seed.wh, returns, lines)
    return "PASS", f"红字入库 {pin} 参照退货单 {returns}：修改数量、单价、备注，删行、删除，退货行累计数一致"


# ---- 外币 ----


def _money(value: Decimal) -> str:
    return str(value.quantize(Decimal("0.01")))


def _want_fx(run: _Run, doc: int, qty: int, cost: int, tax: int) -> None:
    """原币无税单价 cost、税率 tax%：原币、本币（× 汇率）的单价和金额。"""
    net = Decimal(qty * cost)
    total = net * (100 + tax) / 100
    want = [_money(Decimal(one)) for one in (qty, cost, net, total, cost * _RATE, net * _RATE, total * _RATE)]
    got = _rows(run, doc)[0][2:]
    _expect(got == want, f"外币入库行应为 {want}，实际 {got}")


def _foreign_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    currency = run.cell(q.foreign_currency_sql())
    if not currency:
        raise _NotApplicable("账套里没有按乘法折算的外币")
    order, line = _order(run, seed, 5, {"cexch_name": currency, "nflat": _RATE, "iTaxRate": 0}, {"iPerTaxRate": 0})
    pin = run.made(_GEN, _gen_body("purchase_in", order, line, 3, {"cWhCode": seed.wh}), "参照外币订单生成采购入库")
    run.drop("purchase_in", pin)
    _want_fx(run, pin, 3, 1, 0)
    row = int(_rows(run, pin)[0][0])
    run.ok(_UPDATE, _edit(pin, _line(row, iquantity=2, ioricost=5)), "修改外币入库的数量和原币单价")
    _want_fx(run, pin, 2, 5, 0)
    run.ok(_UPDATE, _edit(pin, _line(row, iunitcost=2 * _RATE)), "修改外币入库的本币单价")
    _want_fx(run, pin, 2, 2, 0)
    run.ok(_UPDATE, _edit(pin, _line(row, itaxrate=10), cmemo=_MEMO), "修改外币入库的税率和备注")
    _want_fx(run, pin, 2, 2, 10)
    run.ok(_UPDATE, _edit(pin, _line(row, iunitcost=1)), "本币单价改成折不尽的数")
    run.ok(_UPDATE, _edit(pin, _line(row, iquantity=3)), "只改数量")
    home = run.cell(q.home_price_sql(row))
    _expect(home == "1.000000", f"只改数量时本币单价应保持 1，实际 {home}")
    run.settle(1)
    return "PASS", f"外币入库 {pin}：改数量、原币单价、本币单价、税率，原币与本币金额一致"


# ---- 多张来料不良品处理单 ----


def _reject(run: _Run, base: Pick) -> tuple[int, int, float]:
    """现建检验单 → 生成并审核处理单；返回处理单 ID、行 ID、处理后数量。"""
    check = _made_incoming(run, _FLOW)
    pick = replace(base, check=check, qty=1, inv=safe_lot(run.cell(check_inv_sql(str(check)))))
    doc = run.made(_GEN, body(_FLOW, pick), "生成来料不良品处理单")
    run.drop(_FLOW.kind, doc)
    if state(run.env, run.spec, pick.check).wf == "1":
        raise _NotApplicable("处理单受审批流控制，不能直接审核")
    run.ok(_VERIFY, {"type": _FLOW.kind, "id": doc, "action": "verify"}, "审核处理单")
    run.unverify(_FLOW.kind, doc)
    line, qty, _flag = run.pick(reject_line_sql(str(doc)), 3) or ["0", "0", ""]
    return doc, int(line), float(qty)


def _flags(run: _Run, lines: list[int], want: str, when: str) -> None:
    got = [run.cell(reject_in_state_sql(str(line))).split("|")[-1] for line in lines]
    _expect(got == [want] * len(lines), f"{when}处理单行 BFLAG 应都是 {want}，实际 {got}")


def _reject_body(run: _Run) -> tuple[str, str]:
    base, why = choices(run.env, run.spec, _FLOW)
    why = why or _not_ready(run.env, run.spec, _FLOW.check_biz)
    if base is None or why:
        return "N/A", why
    made = [_reject(run, base) for _ in range(2)]
    inv = run.cell(
        "SET NOCOUNT ON;\nSELECT N'ROW:' + q.CINVCODE AS v FROM dbo.QMREJECTVOUCHER AS q"
        f" WHERE q.ID = {int(made[0][0])};\n"
    )
    wh = run.cell(reject_wh_sql(inv))
    if not wh:
        raise _NotApplicable("挑不到可入库的仓库")
    rows = [{"id": doc, "lines": [{"source_line_id": line, "quantity": qty}]} for doc, line, qty in made]
    request = {"type": "purchase_in", "source_type": _FLOW.kind, "head": {"cWhCode": wh}, "sources": rows}
    pin = _made(run, request, "参照两张不良品处理单生成采购入库")
    lines = [line for _doc, line, _qty in made]
    qtys = [qty for _doc, _line_id, qty in made]
    _flags(run, lines, "1", "生成后")
    _expect(_head(run, pin)[1:3] == ["-", "-"], f"两张到货单、检验单时表头单号应为空，实际 {_head(run, pin)}")
    first, second = (int(row[0]) for row in _rows(run, pin))
    run.ok(_UPDATE, _edit(pin, _line(first, cbmemo=_MEMO, cdefine22=_MEMO), cmemo=_MEMO), "修改备注和自定义项")
    _expect(_head(run, pin)[3:] == [_MEMO], "表头备注没有改")
    _flags(run, lines, "1", "修改后")
    _refuse_edit(run, _edit(pin, _line(first, iquantity=qtys[0] + 1)), (400, "bad_request"), "改数量")
    run.ok(_UPDATE, _edit(pin, _line(first, iquantity=qtys[0], cbmemo=_MEMO)), "数量不变，改备注")
    _flags(run, lines, "1", "数量不变的修改后")
    _refuse_edit(run, _edit(pin, {"op": "delete", "line_id": second}), (400, "bad_request"), "删行")
    _refused(run, request, 409, "已入库完毕的处理单再入库")
    run.settle(1)
    _flags(run, lines, "0", "删除后")
    return "PASS", f"入库单 {pin} 参照处理单 {[one[0] for one in made]}：修改备注，锁定数量，BFLAG 回写与回退"


def _op(run_body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run_case(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, run_body)

    return run_case


PU_RECEIPT_EDIT_OPS = {
    "pu_receipt_multi_return": _op(_return_body),
    "pu_receipt_foreign_edit": _op(_foreign_body),
    "pu_receipt_multi_reject": _op(_reject_body),
}


def pu_receipt_edit_cases() -> list[CaseSpec]:
    own = ("stock", "new:purchase_order", "w:purchase_order", "new:purchase_in", "w:purchase_in")
    arrival = ("new:arrival", "w:arrival", "new:purchase_return")
    quality = ("wf", "new:qm_incoming_inspect", "new:qm_incoming_check", "w:qm_incoming_check", "new:qm_incoming_reject", "w:qm_incoming_reject")
    routes = (_CREATE, _GEN, _UPDATE, _VERIFY, _DELETE)
    flow = tuple("/v1/workflow/" + act for act in ("submit", "approve", "abandon", "withdraw"))
    rows = (
        ("purchase-in-multi-return", "pu_receipt_multi_return", "红字采购入库参照两张采购退货单，修改数量、单价、备注，新增行、删行、删除",
         own + arrival, routes),
        ("purchase-in-foreign-edit", "pu_receipt_foreign_edit", "外币采购入库单修改数量、原币单价、本币单价和税率", own, routes),
        ("purchase-in-multi-reject", "pu_receipt_multi_reject", "采购入库参照两张来料不良品处理单，修改备注和自定义项，数量锁定",
         own + arrival + quality, routes + flow),
    )
    return [CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, optional=True,
                     tags=frozenset(tags), routes=used) for name, op, title, tags, used in rows]
