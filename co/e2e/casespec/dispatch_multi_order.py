"""一张发货单参照多张销售订单（vouchers/generate type=dispatch 的 sources），全程自建自删。

各用例都挑一个不管货位的仓库里可用量 >= 4 的可销售简单存货，自建同客户的销售订单（各 1 行 3 个）并审核。挑不到记 N/A。

dispatch-multi-order：两张订单的业务员不同，sources 依次是后建的订单 1 个、先建的订单 1 个，带幂等键 → 预演后累计发货不变，head 给了
  业务员时用给的 → 生成：source_ids 按请求顺序，表头订单号、部门、业务员取第一张来源，第一张来源的变更人、系统条码不带进来，
  每行的订单号、行号是自己的订单 → 同键重放是同一张 → 修改第二张来源的行为 2 个 →
  审核 → 变更第一张来源的行为 2 个 → 生成销售出库，每条出库行指向自己的订单行 → 删出库、弃审、删发货单，两张订单的累计发货归零；
  每一步核对两张订单行的累计发货。
dispatch-multi-order-refuse：第二张来源超过剩余 409；第三张订单客户、部门、税率不同 409，detail.fields 列出这几列、不列业务员（挑不到
  另一组客户、部门时只改税率）；来源重复 400；行不属于所在来源 400；只有现款结算标志不同 409；核对之后、保存之前第二张订单被别的
  会话发完，保存的事务里重核 409（凭审计行认定走到了事务）。每次都没有生成发货单、累计发货不变。现款结算标志、累计发货用 SQL 改自建订单，用完恢复。
dispatch-multi-order-perm：受限操作员没有第二张订单存货的数据权限时 403，授权后越过。他没有销售订单查询权限时只核对 403
  「没有销售订单查询权限」，存货一项走不到，记 N/A；存货按分类授权的账套也记 N/A。权限行只改测试操作员本人的，用完恢复。
"""

from __future__ import annotations

import os
import time
from collections.abc import Callable
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal

from co.e2e.account_values import other_tax_rate
from co.e2e.calllog_io import pull_audit
from co.e2e.casespec import dispatch_multi_order_sql as q
from co.e2e.casespec.dispatch_add_sql import fh_sql, pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import with_restore
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.perm_check_io import lane_facts
from co.e2e.casespec.perm_write import _auth_restore, _auth_state, _passed, _restricted, _send, _sql_ok
from co.e2e.casespec.perm_write_sql import bus_set_sql, grant_sql, option_set_sql
from co.e2e.casespec.sale_out_trim_sql import so_lines_sql
from co.e2e.casespec.stock_plus import _MEMO, _SALE_TAGS, _dec, _Fail, _guard, _NotApplicable, _Run, _sale_order_lines
from co.e2e.casespec.stock_plus_sql import safe_lot

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_CHANGE = "/v1/vouchers/change"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_SNAP = "/v1/perm/snapshot"
_ORDER_QTY = 3
_SHORT = "超过可生单数量"
_DENIED_DOC = "没有该单据的数据权限"
_NO_ORDER_RIGHT = "没有销售订单查询权限"
_DISPATCH_RIGHT = "SA03020101"
_INVENTORY = ("inventory",)
# 一张来源：（订单 id，订单行 id，数量）。
_Part = tuple[int, str, int]
_Order = tuple[int, str]


def _expect(ok: bool, message: str) -> None:
    if not ok:
        raise _Fail(message)


def _pick(run: _Run) -> list[str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货")
    return parts


def _order(run: _Run, parts: list[str], more: dict | None = None) -> _Order:
    so = _sale_order_lines(run, parts, [(_ORDER_QTY, 1)], more)
    lines = [text.strip() for text in run.cells(so_lines_sql(str(so)))]
    _expect(len(lines) == 1, f"销售订单 {so} 应有 1 行，实际 {len(lines)} 行")
    return so, lines[0]


def _body(run: _Run, wh: str, parts: list[_Part]) -> dict:
    rows = [{"id": so, "lines": [{"source_line_id": int(line), "quantity": qty, "cWhCode": wh}]} for so, line, qty in parts]
    return {"type": "dispatch", "head": {"dDate": run.env.today, "cMemo": _MEMO}, "sources": rows}


def _fh(run: _Run, order: _Order) -> Decimal:
    cell = run.cell(fh_sql(str(order[0])))
    _expect(cell.count("|") == 1, f"回读不到订单 {order[0]} 的累计发货")
    return _dec(cell.split("|")[1])


def _want_fh(run: _Run, orders: list[_Order], want: list[int], when: str) -> None:
    got = [_fh(run, one) for one in orders]
    _expect(got == [Decimal(one) for one in want], f"{when}两张订单的累计发货应为 {want}，实际 {[str(one) for one in got]}")


def _want_row(run: _Run, sql: str, qty: int, what: str) -> None:
    rows = run.cells(sql)
    _expect([row.strip() for row in rows] == [f"{qty}.0000|same|same|same"], f"{what}：{rows}")


def _made(run: _Run, body: dict) -> int:
    payload = run.ok(_GEN, body, "参照两张订单生成发货单")
    dl = payload.get("id")
    if type(dl) is not int or dl <= 0:
        raise _Fail("响应没有新发货单 id")
    run.drop("dispatch", dl)
    want = [one["id"] for one in body["sources"]]
    got = (payload.get("source_ids"), payload.get("source_id"), payload.get("lines"))
    _expect(got == (want, want[0], len(want)), f"source_ids|source_id|lines 是 {got}，应为 {want}")
    again = run.ok(_GEN, body, "同一幂等键重放")
    _expect(again.get("id") == dl, f"重放应返回同一张发货单 {dl}，实际 {again.get('id')}")
    lines = [one["lines"][0]["source_line_id"] for one in body["sources"]]
    _expect(run.cell(q.used_sql([str(one) for one in lines])) == str(len(want)), "重放后发货单行数变了")
    return dl


def _set_qty(run: _Run, route: str, dl: int, so_line: str, qty: int) -> None:
    line = int(run.cell(q.line_id_sql(dl, so_line)) or 0)
    row = {"op": "update", "line_id": line, "iQuantity": qty}
    run.ok(route, {"type": "dispatch", "id": dl, "lines": [row]}, "改数量 " + route.rsplit("/", 1)[1])


def _head_person(run: _Run, body: dict, person: str) -> None:
    """head 给了业务员时用给的，不取第一张来源（只预演）。"""
    asked = {**body, "head": {**body["head"], "cPersonCode": person}, "dry_run": True}
    docs = run.ok(_GEN, asked, "预演指定业务员").get("docs") or []
    heads = [doc.get("head") or {} for doc in docs if doc.get("type") == "dispatch"]
    got = [str(val) for head in heads for key, val in head.items() if key.lower() == "cpersoncode"]
    _expect(got == [person], f"预演发货单的业务员应为 head 给的 {person}，实际 {got}")


def _cycle_body(run: _Run) -> tuple[str, str]:
    parts = _pick(run)
    wh = safe_lot(parts[5])
    person = run.cell(q.other_person_sql(parts[2], parts[3]))
    if not person:
        raise _NotApplicable("账套已审核的销售订单里挑不到第二个在用的业务员")
    older, newer = _order(run, [*parts[:3], person, *parts[4:]]), _order(run, parts)
    _sql_ok(run, q.changer_sql(newer[0]), "给第一张来源写变更人")
    orders = [newer, older]  # 请求顺序由调用方定：表头取请求里的第一张，不是先建的那张
    body = _body(run, wh, [(*newer, 1), (*older, 1)])
    run.ok(_GEN, dict(body, dry_run=True), "预演参照两张订单")
    _head_person(run, body, person)
    _want_fh(run, orders, [0, 0], "预演后")
    dl = _made(run, {**body, "idempotency_key": "e2e-dmo-" + os.urandom(8).hex()})
    _expect(run.cell(q.head_sql(dl, newer[0])) == "same", f"发货单 {dl} 表头订单号、部门、业务员应取第一张来源")
    _expect(run.cell(q.own_marks_sql(dl, newer[0])) == "1|1", f"发货单 {dl} 不应带来源订单的变更人、系统条码")
    for _, line in orders:
        _want_row(run, q.row_sql(dl, line), 1, f"发货单 {dl} 订单行 {line} 数量|订单号|来源单号|行号")
    _want_fh(run, orders, [1, 1], "生成后")
    _set_qty(run, _UPDATE, dl, older[1], 2)
    _want_fh(run, orders, [1, 2], "修改后")
    run.ok(_VERIFY, {"type": "dispatch", "id": dl, "action": "verify"}, "审核发货单")
    run.unverify("dispatch", dl)
    _set_qty(run, _CHANGE, dl, newer[1], 2)
    _want_fh(run, orders, [2, 2], "变更后")
    out = run.made(_GEN, {"type": "sale_out", "id": dl}, "生成销售出库单")
    run.drop("sale_out", out)
    for _, line in orders:
        _want_row(run, q.out_row_sql(out, line), 2, f"出库单 {out} 订单行 {line} 数量|订单行|订单号|发货行")
    run.settle(2)  # 删出库、弃审
    _want_fh(run, orders, [2, 2], "弃审后")
    run.settle(1)  # 删发货单
    _want_fh(run, orders, [0, 0], "删除后")
    return "PASS", f"发货单 {dl} 参照业务员不同的订单 {newer[0]}、{older[0]}，出库单 {out}；修改、审核、变更、出库、撤回后两张订单累计发货归零"


def _foreign(run: _Run, parts: list[str]) -> tuple[_Order, set[str]]:
    """第三张订单：税率不同；挑得到时客户、部门、业务员也不同。返回订单和应报的列名（业务员不核对，不报）。"""
    fields, use = {"itaxrate"}, list(parts)
    other = run.pick(q.other_order_sql(parts[0], parts[2], parts[3]), 3)
    if other is not None:
        use[0], use[2], use[3] = other
        fields |= {"ccuscode", "cdepcode"}
    return _order(run, use, {"iTaxRate": other_tax_rate(run.env.bag)}), fields


def _refused(run: _Run, body: dict, want: tuple[int, str], text: str) -> dict:
    status, payload = run.send(_GEN, body)
    if status == 200 and type(payload.get("id")) is int:
        run.drop("dispatch", payload["id"])
    got = (status, str(payload.get("field")))
    _expect(got == want and text in str(payload.get("message")), f"应为 {want}「{text}」，实际 {got} {payload.get('message')}")
    return payload


def _checked(result: tuple[str, str]) -> str:
    """with_restore 的结论：失败时抛出，否则返回说明。"""
    if result[0] != "PASS":
        raise _Fail(result[1])
    return result[1]


def _cash_differs(run: _Run, body: dict, order: int) -> str:
    """两张订单只有现款结算标志不同。"""
    def ask() -> tuple[str, str]:
        _sql_ok(run, q.cash_sql(order, 1), "把第二张订单改成现款结算")
        payload = _refused(run, body, (409, "sources.1"), "须与第一张来源相同")
        fields = (payload.get("detail") or {}).get("fields")
        _expect(fields == ["bcashsale"], f"只有现款结算标志不同时 detail.fields 应为 bcashsale，实际 {fields}")
        return "PASS", "现款结算标志不同 409"

    def undo() -> str:
        _sql_ok(run, q.cash_sql(order, 0), "恢复现款结算标志")
        return ""

    return _checked(with_restore(ask, (("恢复现款结算标志", undo),)))


def reached_save(rows: list[dict], ids: list[int]) -> bool:
    """审计里有没有这组来源在保存的事务里被拒的一行：开始事务之后才写 trancount_before，首次核对拒绝时为空。"""
    return any(
        row.get("source_ids") == ids and row.get("message") == _SHORT and str(row.get("trancount_before") or "").strip()
        for row in rows
    )


def _shipped_between(run: _Run, body: dict, so_line: str) -> str:
    """别的会话持第二张订单行的更新锁：桥的首次核对读到旧的累计发货，保存的事务等到锁放开后读到已发完。

    两处拒绝的响应相同，凭审计行认定是事务里的那一次。"""
    def ask() -> tuple[str, str]:
        with ThreadPoolExecutor(max_workers=1) as pool:
            other = pool.submit(run.cell, q.shipped_between_sql(so_line))
            time.sleep(3)  # 等对方先拿到锁
            _expect(not other.done(), "模拟发货的会话没有持住锁")
            _refused(run, body, (409, "sources.1"), _SHORT)
            _expect(other.result() == "1", "模拟发货应改 1 行")
        rows = pull_audit(run.env.ctx, run.env.today.replace("-", ""))
        _expect(reached_save(rows, [one["id"] for one in body["sources"]]), "审计里没有事务内的拒绝：请求没有走到保存，重核没有测到")
        return "PASS", "核对后被别的会话发完 409"

    def undo() -> str:
        _sql_ok(run, q.unship_sql(so_line), "恢复累计发货")
        return ""

    return _checked(with_restore(ask, (("恢复累计发货", undo),)))


def _perm_body(run: _Run) -> tuple[str, str]:
    """受限操作员只有第一张订单存货的数据权限。"""
    op, _snap = _restricted(run)
    if "inventory" in lane_facts(run.env, run.spec).classes:
        raise _NotApplicable("账套的存货按分类授权，权限行记的是分类编码，本用例按存货编码授权")
    state = _auth_state(run, op, _INVENTORY)
    parts = _pick(run)
    wh = safe_lot(parts[5])
    inv = run.cell(q.other_inv_sql(wh, parts[4]))
    if not inv:
        raise _NotApplicable("账套挑不到第二个可销售简单存货")
    first, second = _order(run, parts), _order(run, [*parts[:4], inv, parts[5]])
    ask = (_GEN, _body(run, wh, [(*first, 1), (*second, 1)]))
    status, _code, text, _payload = _send(run, op, *ask)
    if status == 403 and _DISPATCH_RIGHT in text:
        raise _NotApplicable("受限操作员没有发货单新增权限，桥在写入前就拒绝，走不到来源核对")
    if status == 403 and text == _NO_ORDER_RIGHT:
        raise _NotApplicable(f"缺查询权限时已 403「{_NO_ORDER_RIGHT}」；受限操作员没有该功能权限，存货数据权限一项走不到")

    def body() -> tuple[str, str]:
        _sql_ok(run, bus_set_sql("inventory", 1), "打开 inventory 对象开关")
        _sql_ok(run, option_set_sql("inventory", "True"), "打开销售选项 bAuth_Inv")
        _sql_ok(run, grant_sql(op.code, "inventory", safe_lot(parts[4])), "授予第一张订单存货的权限")
        got = _send(run, op, *ask)
        seen = (got[0], got[1], got[2], got[3].get("field"))
        _expect(seen == (403, "no_permission", _DENIED_DOC, "sources.1"), f"没有第二张订单存货的权限应 403，实际 {seen}"[:240])
        _sql_ok(run, grant_sql(op.code, "inventory", safe_lot(inv)), "授予第二张订单存货的权限")
        return "PASS", "没有第二张订单存货的数据权限 403，授权后 " + _passed(run, op, ask, _DENIED_DOC, "两个存货都有权限")

    return with_restore(body, _auth_restore(run, op, _INVENTORY, state))


def _refuse_body(run: _Run) -> tuple[str, str]:
    parts = _pick(run)
    wh = safe_lot(parts[5])
    orders = [_order(run, parts), _order(run, parts)]
    first, second = orders
    _refused(run, _body(run, wh, [(*first, 1), (*second, _ORDER_QTY + 1)]), (409, "sources.1"), _SHORT)
    foreign, fields = _foreign(run, parts)
    payload = _refused(run, _body(run, wh, [(*first, 1), (*foreign, 1)]), (409, "sources.1"), "须与第一张来源相同")
    detail = payload.get("detail") or {}
    got = set(detail.get("fields") or [])
    _expect(detail.get("reason") == "source_mismatch" and fields <= got and "cpersoncode" not in got,
            f"detail.fields 应含 {sorted(fields)}、不含业务员，实际 {detail}")
    _refused(run, _body(run, wh, [(*first, 1), (*first, 1)]), (400, "sources.1.id"), "来源单据重复")
    stray = _body(run, wh, [(*first, 1), (second[0], foreign[1], 1)])
    _refused(run, stray, (400, "sources.1.lines.0.source_line_id"), "明细行不存在")
    pair = _body(run, wh, [(*first, 1), (*second, 1)])
    notes = [_cash_differs(run, pair, second[0]), _shipped_between(run, pair, second[1])]
    lines = [first[1], second[1], foreign[1]]
    _expect(run.cell(q.used_sql(lines)) == "0", "被拒后不应有参照这些订单行的发货单行")
    _want_fh(run, orders, [0, 0], "被拒后")
    return "PASS", f"第二张来源超量 409；{'、'.join(sorted(got))} 不同 409；来源重复、行不属于来源 400；{'；'.join(notes)}"


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run_case(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_case


DISPATCH_MULTI_OPS = {"dispatch_multi_order": _op(_cycle_body), "dispatch_multi_refuse": _op(_refuse_body),
                      "dispatch_multi_perm": _op(_perm_body)}


def dispatch_multi_cases() -> list[CaseSpec]:
    refuse = (_CREATE, _VERIFY, _GEN, _DELETE)
    return [
        CaseSpec("dispatch-multi-order", "一张发货单参照两张销售订单：生成、修改、审核、变更、出库、撤回，累计发货归零", (),
                 (Step("custom", sql_name="dispatch_multi_order", id_from="none"),), True, tags=_SALE_TAGS,
                 routes=(*refuse, _UPDATE, _CHANGE)),
        CaseSpec("dispatch-multi-order-refuse", "发货单参照多张销售订单的拒绝：超量、表头字段不同、来源重复、行不属于来源、保存前被发完", (),
                 (Step("custom", sql_name="dispatch_multi_refuse", id_from="none"),), True, tags=_SALE_TAGS | {"audit"},
                 routes=refuse),
        CaseSpec("dispatch-multi-order-perm", "受限操作员没有第二张来源订单存货的数据权限时，合并发货 403", (),
                 (Step("custom", sql_name="dispatch_multi_perm", id_from="none"),), True, optional=True,
                 tags=_SALE_TAGS | {"perm"}, routes=(*refuse, _SNAP), exclusive=True),
    ]
