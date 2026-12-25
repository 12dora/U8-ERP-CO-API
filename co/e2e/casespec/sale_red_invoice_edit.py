"""先开票销售发票与红字销售发票的新增、修改（sale_red_invoice_edit）。

sale-red-invoice-advance：挑客户、仓库和不管批次的存货，vouchers/create red=true 新增红字先开票发票 2 个（不受「普通销售必有订单」限制）→
  核对红字、iDisp=0、数量合计 −2、还没有退货单 → 修改为 3 个、改含税单价和备注并回读 → 复核（先预演）→ 核对 U8 生成的退货单 → 弃复（先预演），退货单
  不在 → 再改数量 → 删除。
sale-invoice-advance-cycle：临时改销售选项（独占，结束按原值改回）。bMustSO_ptxs、bMustSO_thbydd 都打开时红字先开票 409（U8 拒绝）→
  关掉 bMustSO_ptxs，新增蓝字先开票发票两次（第一张删除让出单号）→ 改回第一张的单号并改数量 → 复核（U8 生成发货单）→ 弃复 → 删除。
sale-red-from-blue-edit：自建订单、发货单、蓝字发票 3 个并复核 → 红冲 1 个（行 isum、表头 chdefineN、表体 cbdefineN，账套有列时）→
  修改为 4 个、3.000001 个 409（剩余 3）→ 修改为 2 个并改备注 → 核对数量、蓝字行关联不变 → 新增行 400 → 改价税合计 → 日期早于蓝字 400（当月 1 日
  不查）→
  删除红字发票并核对扩展自定义项行已删 → 清理蓝字链。蓝字发票复核又弃复后删除可能 409，处理同 sale-red-from-blue。
"""

from __future__ import annotations

from datetime import date, timedelta

from co.e2e.casespec import flip_util as fu
from co.e2e.casespec import srcless_sql as picks
from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_blue_red import _blue
from co.e2e.casespec.sale_blue_red_sql import inv_gone_sql
from co.e2e.casespec.sale_red_invoice_edit_sql import (
    MUST_SO,
    MUST_SO_BACK,
    code_sql,
    extra_cols_sql,
    extra_rows_sql,
    must_so_set_sql,
    must_so_sql,
    red_edit_sql,
    red_line_sql,
)
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dispatch, _Fail, _guard, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import safe_lot

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_MEMO = "U8CO-E2E-RED"
_TEXT = "E2E"
_KIND = "sale_invoice"


def _want(run: _Run, query: str, want: str, what: str) -> None:
    got = run.cell(query)
    if got != want:
        raise _Fail(f"{what}：应为 {want}，实际 {got or '无'}")


def _line(run: _Run, inv: int) -> int:
    cell = run.cell(red_line_sql(str(inv)))
    if not cell.isdigit():
        raise _Fail(f"红字发票 {inv} 没有明细行")
    return int(cell)


def _update(inv: int, line: dict, head: dict | None = None) -> dict:
    body: dict = {"type": _KIND, "id": inv, "lines": [{"op": "update", **line}]}
    if head:
        body["head"] = head
    return body


def _refuse(run: _Run, body: dict, want: int, what: str) -> None:
    status, payload = run.send(_UPDATE, body)
    if status != want:
        raise _Fail(f"{what}应 {want}，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])


_NO_PICK = "账套挑不到普通销售发货单里的客户、仓库和简单存货"


def _advance_req(run: _Run, parts: list[str], red: bool) -> dict:
    head = {"ccuscode": parts[1], "cstcode": parts[2], "ddate": run.env.today, "cmemo": _MEMO}
    if red:
        head["red"] = True
    if parts[6]:
        head["cdepcode"] = parts[6]
    line = {"cwhcode": parts[3], "cinvcode": parts[4], "iquantity": 2, "itaxunitprice": 5}
    return {"type": _KIND, "head": head, "lines": [line]}


def _preview(run: _Run, inv: int, action: str, kind: str, state: str) -> int:
    """预演复核 / 弃复：docs 里恰好一张 U8 按发票生成的单据，类型和状态符合。返回它的主键。"""
    body = {"type": _KIND, "id": inv, "action": action, "dry_run": True}
    docs = run.ok(_VERIFY, body, f"预演 {action}").get("docs") or []
    made = [doc for doc in docs if doc.get("type") in ("dispatch", "sale_return")]
    if [(doc.get("type"), doc.get("state")) for doc in made] != [(kind, state)]:
        raise _Fail(f"预演 {action} 应有一张 {kind}（{state}），实际 {[(d.get('type'), d.get('state')) for d in made]}")
    return int(made[0]["id"])


def _bill_cycle(run: _Run, inv: int, kind: str) -> str:
    """复核前没有发货单 → 复核后 U8 生成一张 → 弃复后又没有，预演同样列出这张单据。返回生成的 kind（发货单 / 退货单）主键。"""
    if run.cell(picks.made_dispatch_sql(inv)):
        raise _Fail("复核前已有 SBVID 指回本发票的发货单")
    _preview(run, inv, "verify", kind, "exists")
    if run.cell(picks.made_dispatch_sql(inv)):
        raise _Fail("预演复核后留下了发货单")
    run.ok(_VERIFY, {"type": _KIND, "id": inv, "action": "verify"}, "复核先开票发票")
    run.unverify(_KIND, inv)
    made = run.cell(picks.made_dispatch_sql(inv))
    if not made:
        raise _Fail("复核后没有 SBVID 指回本发票的发货单")
    if str(_preview(run, inv, "unverify", kind, "deleted")) != made:
        raise _Fail(f"预演弃复列出的单据不是 {made}")
    run.settle(1)
    if run.cell(picks.made_dispatch_sql(inv)):
        raise _Fail("弃复后 U8 生成的发货单仍在")
    return made


def _advance_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(picks.sale_pick_sql(), 7)
    if parts is None:
        return "N/A", _NO_PICK
    red = run.made(_CREATE, _advance_req(run, parts, True), "新增红字先开票发票")
    run.drop(_KIND, red)
    _want(run, red_edit_sql(str(red)), f"1|0|-2.0000|-10.00|0|{_MEMO}", "红字先开票发票 红字|iDisp|数量|价税合计|蓝字行|备注")
    change = {"line_id": _line(run, red), "iquantity": 3, "itaxunitprice": 4}
    run.ok(_UPDATE, _update(red, change, {"cmemo": _TEXT}), "修改红字先开票发票")
    _want(run, red_edit_sql(str(red)), f"1|0|-3.0000|-12.00|0|{_TEXT}", "修改后")
    made = _bill_cycle(run, red, "sale_return")
    run.ok(_UPDATE, _update(red, {"line_id": _line(run, red), "iquantity": 1}), "弃复后修改红字先开票发票")
    _want(run, red_edit_sql(str(red)), f"1|0|-1.0000|-4.00|0|{_TEXT}", "弃复后修改")
    run.settle(1)
    _want(run, inv_gone_sql(str(red)), "0", "删除后发票行数")
    return "PASS", f"红字先开票发票 {red}：新增、修改、复核（退货单 {made}）、弃复、删除通过"


def _extras(run: _Run) -> tuple[dict, dict]:
    """账套里 chdefineN / cbdefineN 各取一列放得下短文本的；没有就不带。"""
    cols = (run.cell(extra_cols_sql()) or "|").split("|")
    return ({cols[0]: _TEXT} if cols[0] else {}), ({cols[1]: _TEXT} if cols[1] else {})


def _edits(run: _Run, red: int, blue_line: int, dline: str) -> None:
    line = _line(run, red)
    _refuse(run, _update(red, {"line_id": line, "iquantity": 4}), 409, "红字发票改成 4 个（蓝字 3 个）")
    _refuse(run, _update(red, {"line_id": line, "iquantity": 3.000001}), 409, "红字发票改成 3.000001 个（蓝字 3 个）")
    run.ok(_UPDATE, _update(red, {"line_id": line, "iquantity": 2}, {"cmemo": _MEMO}), "红字发票改成 2 个")
    if not run.cell(red_edit_sql(str(red))).startswith("1|") or run.cell(red_edit_sql(str(red))).split("|")[2:] != [
        "-2.0000", "-1.80", str(blue_line), _MEMO,
    ]:
        raise _Fail(f"改数量后实际 {run.cell(red_edit_sql(str(red)))}")
    add = {"op": "add", "source_line_id": int(dline), "iquantity": 1}
    _refuse(run, _update(red, add), 400, "红冲发票新增行")
    run.ok(_UPDATE, _update(red, {"line_id": line, "isum": -1.5}), "红字发票改价税合计")
    if run.cell(red_edit_sql(str(red))).split("|")[2:5] != ["-2.0000", "-1.50", str(blue_line)]:
        raise _Fail(f"改价税合计后实际 {run.cell(red_edit_sql(str(red)))}")
    today = date.fromisoformat(run.env.today)
    if today.day > 1:
        early = {"type": _KIND, "id": red, "head": {"ddate": (today - timedelta(days=1)).isoformat()}}
        _refuse(run, early, 400, "红字发票日期早于蓝字")


def _finish(run: _Run, inv: int, note: str) -> tuple[str, str]:
    """弃复并删除蓝字发票；删除 409（U8 不回退已复核开票数量）时连同发货单、订单留给快照还原。"""
    run.settle(1)
    route, extra, what = run.undo.pop()
    status, payload = run.send(route, extra)
    if status == 200:
        return "PASS", note + "；蓝字链已清理"
    if status == 409:
        run.undo.clear()
        return "PASS", note + f"；蓝字发票 {inv} 弃复后删除 409，留给快照还原"
    raise _Fail(f"{what} {inv}：{status} {payload.get('message')}"[:200])


def _flush_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", "账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货"
    so = _sale_order(run, parts, 3)
    dl, dline = _dispatch(run, so, safe_lot(parts[5]), 3, "")
    inv, blue_line, _vouch = _blue(run, dl, dline)
    run.ok(_VERIFY, {"type": _KIND, "id": inv, "action": "verify"}, "复核蓝字发票")
    run.unverify(_KIND, inv)
    head, extra = _extras(run)
    line = {"source_line_id": blue_line, "quantity": 1, "isum": -0.9, **extra}
    body = {"type": _KIND, "id": inv, "source_type": _KIND, "head": head, "lines": [line]}
    red = run.made(_GEN, body, "红冲蓝字发票 1 个")
    run.drop(_KIND, red)
    if run.cell(red_edit_sql(str(red))).split("|")[2:5] != ["-1.0000", "-0.90", str(blue_line)]:
        raise _Fail(f"红冲后实际 {run.cell(red_edit_sql(str(red)))}")
    want = str(int(bool(head)) + int(bool(extra)))
    _want(run, extra_rows_sql(str(red), str(_line(run, red)), _TEXT, tuple(head) + tuple(extra)), want, "扩展自定义项行数")
    red_line = _line(run, red)
    _edits(run, red, blue_line, dline)
    run.settle(1)
    _want(run, inv_gone_sql(str(red)), "0", "删除后红字发票行数")
    _want(run, extra_rows_sql(str(red), str(red_line), "", tuple(head) + tuple(extra)), "0", "删除后扩展自定义项行数")
    return _finish(run, inv, f"蓝字发票 {inv} 红冲为 {red}：isum、扩展自定义项 {want} 项、改数量和价税合计、删除通过")


def _set_option(env: Env, spec: CaseSpec, name: str, value: str) -> None:
    now = fu.row(env, spec, must_so_sql(name))
    if len(now) != 2 or now[0] != "1":
        raise _Fail(f"销售选项 {name} 不是恰好一行")
    if now[1] != value and fu.rowcount(env, spec, must_so_set_sql(name, value, now[1])) != 1:
        raise _Fail(f"销售选项 {name} 没有改成 {value or '空'}")


def _undo_option(env: Env, spec: CaseSpec, name: str, value: str) -> str:
    _set_option(env, spec, name, value)
    return ""


def _blue_advance(run: _Run, parts: list[str]) -> str:
    body = _advance_req(run, parts, False)
    first = run.made(_CREATE, body, "新增蓝字先开票发票")
    run.drop(_KIND, first)
    code = run.cell(code_sql(str(first)))
    second = run.made(_CREATE, body, "新增第二张蓝字先开票发票")
    run.undo.insert(0, (_DELETE, {"type": _KIND, "id": second}, "删除" + _KIND))
    run.settle(1)
    line = {"line_id": _line(run, second), "iquantity": 3}
    run.ok(_UPDATE, _update(second, line), "修改蓝字先开票发票")
    run.ok(_UPDATE, {"type": _KIND, "id": second, "head": {"csbvcode": code}}, "先开票发票改单号")
    _want(run, code_sql(str(second)), code, "改单号后")
    _want(run, red_edit_sql(str(second)), f"0|0|3.0000|15.00|0|{_MEMO}", "修改后")
    made = _bill_cycle(run, second, "dispatch")
    run.settle(1)
    _want(run, inv_gone_sql(str(second)), "0", "删除后发票行数")
    return made


def _cycle_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(picks.sale_pick_sql(), 7)
    if parts is None:
        return "N/A", _NO_PICK
    _set_option(run.env, run.spec, MUST_SO, "TRUE")
    _set_option(run.env, run.spec, MUST_SO_BACK, "TRUE")
    status, payload = run.send(_CREATE, _advance_req(run, parts, True))
    if status == 200:
        run.drop(_KIND, int(payload["id"]))
    if status != 409 or payload.get("code") != "u8_rejected" or "必有订单" not in str(payload.get("message")):
        raise _Fail(f"退货必有订单时红字先开票应 409，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])
    _set_option(run.env, run.spec, MUST_SO, "FALSE")
    made = _blue_advance(run, parts)
    return "PASS", f"退货必有订单时红字 409；蓝字先开票新增、修改、改单号、复核（发货单 {made}）、弃复、删除通过"


def sale_invoice_advance_cycle(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    old = {name: fu.row(env, spec, must_so_sql(name)) for name in (MUST_SO, MUST_SO_BACK)}
    if any(len(now) != 2 or now[0] != "1" for now in old.values()):
        return "N/A", "销售选项 bMustSO_ptxs、bMustSO_thbydd 不是各恰好一行，不动选项"
    undos = tuple(
        ("恢复 " + name, lambda name=name, value=now[1]: _undo_option(env, spec, name, value)) for name, now in old.items()
    )
    return fu.with_restore(lambda: _guard(env, spec, _cycle_body), undos)


def sale_red_invoice_advance(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _advance_body)


def sale_red_from_blue_edit(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _flush_body)


RED_INVOICE_EDIT_OPS = {
    "sale_red_invoice_advance": sale_red_invoice_advance,
    "sale_red_from_blue_edit": sale_red_from_blue_edit,
    "sale_invoice_advance_cycle": sale_invoice_advance_cycle,
}
_TAGS = _SALE_TAGS | frozenset(("new:sale_invoice", "w:sale_invoice", "new:sale_return"))
_CASES = (
    ("sale-red-invoice-advance", "红字先开票销售发票：新增、修改、复核（U8 生成退货单）、弃复、删除", "sale_red_invoice_advance",
     (_CREATE, _UPDATE, _VERIFY, _DELETE)),
    ("sale-red-from-blue-edit", "红冲发票带价税合计和扩展自定义项，修改数量、金额、备注，超剩余 409；自建单据并清理", "sale_red_from_blue_edit",
     (_CREATE, _GEN, _UPDATE, _VERIFY, _DELETE)),
    ("sale-invoice-advance-cycle", "先开票销售发票：退货必有订单时红字 409；蓝字新增、修改、改单号、复核、弃复、删除，选项原样恢复",
     "sale_invoice_advance_cycle", (_CREATE, _UPDATE, _VERIFY, _DELETE)),
)
_EXCLUSIVE = "sale-invoice-advance-cycle"


def red_invoice_edit_cases() -> list[CaseSpec]:
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=_TAGS, routes=routes,
                 exclusive=name == _EXCLUSIVE)
        for name, title, op, routes in _CASES
    ]
