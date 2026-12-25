"""销售出库单复合修改（vouchers/update type=sale_out 带 dispatch、reverify、unverify）：改日期、加减数量与来源发货单同一事务。

sale-out-joint-update：挑一个不管货位的仓库里可用量 >= 4 的可销售简单存货，自建 4 个的销售订单并审核，参照生成 2 个的
发货单并审核，参照生成 2 个的出库单（不审核）→
预演：出库 3、发货 3、出库与发货同改日期 → 200、dry_run=true，快照（数量、累计出库、订单累计发货、审核人、两张单的日期和 ufts）不变 →
正式（带幂等键）→ 出库 3、发货 3、累计出库 3、订单累计发货 +1、两张单的日期为新日期；同一幂等键重放 200 →
第二步失败：发货日期改回登录日期（先写）、出库 4、发货减到 2（低于出库，U8 拒绝）→ 409，快照（含发货日期、ufts）与上一步完全相同 →
减回：出库 2、发货 2 → 200，累计出库 2、订单累计发货回到原值 →
审核出库单；不带 reverify 再改 → 409 state_mismatch；带 reverify 出库 3、发货 3 → 200、仍已审核、数量 3 →
（有库存已结账的月份时）按结账月份的日期登录、带 reverify 改到结账月份 → 409 period_closed，快照不变 →
（有销售管理已结账的月份时）发货日期改到结账月份 → 409 period_closed（写入策略 sameMonth 为 block 的通道上桥先答
409 cross_month，detail 是发货单的新日期），快照不变 →
带 unverify 改发货日期 → 200、出库单未审核、发货日期为登录日期（之后重新审核，供清理弃审）→
带 reverify 给出库行换项目 → 200、行上是新项目、仍已审核（账套没有两个未关闭项目时不测）→
清理：弃审、删除出库单，弃审删除发货单、订单。清理前按发货行对账（sale_out_hdefine_update._reconcile）。
步骤 kind 为 "custom"，sql_name 是操作名（SALE_OUT_JOINT_OPS 并入 ops_run）。挑不到数据记 N/A。
"""

from __future__ import annotations

import os
from datetime import date, timedelta

from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.dispatch_hdefine_update import _brief
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_out_hdefine_update import _gone, _reconcile, _State
from co.e2e.casespec.sale_out_joint_update_sql import closed_month_sql, out_line_sql, snap_sql
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dispatch, _Fail, _NotApplicable, _Run, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import safe_lot
from co.e2e.casespec.stock_project import _projects, _want_project

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_UPDATE = "/v1/vouchers/update"


class _Doc:
    """本用例的出库单、出库行、发货单、发货行。"""

    def __init__(self, out: int, out_line: int, dl: int, dl_line: int) -> None:
        self.out, self.out_line, self.dl, self.dl_line = out, out_line, dl, dl_line

    def body(self, out_qty: int, disp_qty: int | None, disp_date: str | None = None, **extra) -> dict:
        body: dict = {"type": "sale_out", "id": self.out, "lines": [{"op": "update", "line_id": self.out_line, "iquantity": out_qty}]}
        disp: dict = {"id": self.dl}
        if disp_date is not None:
            disp["ddate"] = disp_date
        if disp_qty is not None:
            disp["lines"] = [{"line_id": self.dl_line, "iquantity": disp_qty}]
        if len(disp) > 1:
            body["dispatch"] = disp
        body.update(extra)
        return body


def _snap(run: _Run, doc: _Doc) -> list[str]:
    row = run.cell(snap_sql(str(doc.out), str(doc.dl_line))).split("|")
    if len(row) != 9:
        raise _Fail(f"出库单 {doc.out} 快照读不出：{row}")
    return row


def _want(snap: list[str], qty: int, fh: str) -> None:
    got = (snap[0], snap[1], snap[2], snap[3])
    want = (f"{qty}.0000",) * 3 + (fh,)
    if got != want:
        raise _Fail(f"出库/发货/累计出库/订单累计发货应为 {want}，实际 {got}")


def _other_day(today: str) -> str:
    """同月的明天；月末当天就是今天（出库日期不能早于发货单审核日期即今天，也不跨月）。"""
    day = date.fromisoformat(today)
    nxt = day + timedelta(days=1)
    return (nxt if nxt.month == day.month else day).isoformat()


def _make(run: _Run, state: _State) -> _Doc:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货")
    so = _sale_order(run, parts, 4)
    dl, line = _dispatch(run, so, safe_lot(parts[5]), 2, "")
    state.dl_line = line
    out = _sale_out(run, dl, line, [(2, "", "")])
    state.outs.add(out)
    return _Doc(out, int(run.cell(out_line_sql(str(out))) or 0), dl, int(line))


def _raise(run: _Run, doc: _Doc, day: str) -> tuple[list[str], str]:
    before = _snap(run, doc)
    body = doc.body(3, 3, day, head={"ddate": day})
    payload = run.ok(_UPDATE, {**body, "dry_run": True}, "预演复合修改")
    if payload.get("dry_run") is not True or _snap(run, doc) != before:
        raise _Fail("预演应 dry_run=true 且不落库")
    fh = f"{float(before[3]) + 1:.4f}"
    keyed = {**body, "idempotency_key": "e2e-sojoint-" + os.urandom(8).hex()}
    for what in ("复合修改加数量、改日期（带幂等键）", "同一幂等键重放"):
        if run.ok(_UPDATE, keyed, what).get("id") != doc.out:
            raise _Fail(what + "应返回同一张出库单")
    after = _snap(run, doc)
    _want(after, 3, fh)
    if (after[5], after[8]) != (day, day):
        raise _Fail(f"出库日期、发货日期应为 {day}，实际 {after[5]}、{after[8]}")
    return after, before[3]


def _atomic(run: _Run, doc: _Doc, before: list[str]) -> str:
    """先写发货日期、再被 U8 拒绝（发货减到低于出库）→ 409 u8_rejected 且整笔回滚。库存选项不允许超发货单出库时
    桥在调用 U8 之前就 409 over_dispatch，这一步不证明回滚（记未测）。"""
    status, payload = run.send(_UPDATE, doc.body(4, 2, run.env.today))
    code = payload.get("code")
    if status != 409 or code not in ("u8_rejected", "over_dispatch"):
        raise _Fail(f"发货减到低于出库应 409 u8_rejected，实际 {_brief(status, payload)}")
    if _snap(run, doc) != before:
        raise _Fail("第二步失败后出库单、发货单（含发货日期）、累计数或 ufts 有变化，没有整笔回滚")
    if code == "over_dispatch":
        return "库存选项不允许超发货单出库，桥预先 409 over_dispatch，未测后一步被拒的回滚"
    return "先改发货日期、后一步被 U8 拒绝 409 且快照（含发货日期、ufts）不变"


def _reverify(run: _Run, doc: _Doc, fh0: str, state: _State) -> str:
    run.ok(_VERIFY, {"type": "sale_out", "id": doc.out, "action": "verify"}, "审核销售出库单")
    run.unverify("sale_out", doc.out)
    state.unverify.add(doc.out)  # 清理前对账（_reconcile）据此不再补登记弃审
    status, payload = run.send(_UPDATE, doc.body(3, 3))
    if status != 409 or payload.get("code") != "state_mismatch":
        raise _Fail(f"已审核不带 reverify 应 409 state_mismatch，实际 {_brief(status, payload)}")
    run.ok(_UPDATE, doc.body(3, 3, reverify=True), "带 reverify 改已审核的出库单")
    after = _snap(run, doc)
    _want(after, 3, f"{float(fh0) + 1:.4f}")
    if not after[4]:
        raise _Fail("带 reverify 改完后出库单应仍已审核")
    closed = run.cell(closed_month_sql())
    if not closed:
        return "账套没有库存已结账的月份，未测结账拒绝"
    target = _mid(closed)
    # 按目标日期登录：跨月检查（sameMonth）只比出库单新日期与登录日期，block 的通道上也走到结账检查。
    status, payload = run.send(_UPDATE, {**doc.body(3, None, reverify=True), "head": {"ddate": target}, "date": target})
    if status != 409 or payload.get("code") != "period_closed" or _snap(run, doc) != after:
        raise _Fail(f"改到库存已结账月份应 409 period_closed 且不变，实际 {_brief(status, payload)}")
    return f"改到 {target[:7]} 409 period_closed"


def _mid(closed: str) -> str:
    year, month = closed.split("|")
    return f"{year}-{int(month):02d}-15"


def _dispatch_closed(run: _Run, doc: _Doc) -> str:
    """发货日期改到销售管理已结账的月份：409 period_closed；sameMonth block 的通道上跨月检查先拦（409 cross_month，
    detail 是发货单的新日期）。两种都不落库。"""
    closed = run.cell(closed_month_sql("bflag_SA"))
    if not closed:
        return "账套没有销售管理已结账的月份，未测发货日期结账拒绝"
    target = _mid(closed)
    before = _snap(run, doc)
    status, payload = run.send(_UPDATE, doc.body(3, None, target, reverify=True))
    detail = payload.get("detail") or {}
    code = payload.get("code")
    gated = code == "cross_month" and detail.get("type") == "dispatch" and detail.get("doc_date") == target
    closed = code == "period_closed" and payload.get("field") == "dispatch.ddate"
    if status != 409 or not (closed or gated) or _snap(run, doc) != before:
        raise _Fail(f"发货日期改到销售已结账月份应 409 period_closed 且不变，实际 {_brief(status, payload)}")
    return f"发货日期改到 {target[:7]} 409 {code}"


def _unverify(run: _Run, doc: _Doc) -> str:
    """已审核的出库单带 unverify 改发货日期：同一事务弃审、改完不审核。之后重新审核（清理按已审核弃审再删）。"""
    today = run.env.today
    run.ok(_UPDATE, doc.body(3, None, today, unverify=True), "带 unverify 改发货日期")
    after = _snap(run, doc)
    if after[4] or after[8] != today or after[0] != "3.0000":
        raise _Fail(f"带 unverify 改完出库单应未审核、发货日期 {today}、数量 3，实际 {after[4]!r} {after[8]} {after[0]}")
    run.ok(_VERIFY, {"type": "sale_out", "id": doc.out, "action": "verify"}, "重新审核销售出库单（供清理）")
    return f"带 unverify 改完未审核、发货日期 {today}"


def _project(run: _Run, doc: _Doc) -> str:
    """复合修改同时换项目：项目在同一事务的第一次写之前锁定复核。"""
    try:
        ref = _projects(run).first
    except _NotApplicable:
        return "账套没有可用项目，未测复合修改换项目"
    body = doc.body(3, None, reverify=True)
    body["lines"][0].update(ref)
    run.ok(_UPDATE, body, "带 reverify 换项目")
    _want_project(run, ("sale_out", doc.out), ref, "复合修改换项目")
    if not _snap(run, doc)[4]:
        raise _Fail("带 reverify 换项目后出库单应仍已审核")
    return "带 reverify 换项目后仍已审核"


def _run_body(run: _Run, state: _State) -> tuple[str, str]:
    doc = _make(run, state)
    day = _other_day(run.env.today)
    after, fh0 = _raise(run, doc, day)
    atomic = _atomic(run, doc, after)
    run.ok(_UPDATE, doc.body(2, 2), "复合修改减数量")
    _want(_snap(run, doc), 2, fh0)
    closed = _reverify(run, doc, fh0, state)
    sa_closed = _dispatch_closed(run, doc)
    off = _unverify(run, doc)
    project = _project(run, doc)
    return "PASS", (
        f"出库单 {doc.out}：预演不落库；出库与发货同改 2→3、两张单日期 {day}（幂等重放同一张）；{atomic}；减回 2；已审核不带 reverify 409，带 reverify 改到 3 仍已审核；{closed}；{sa_closed}；{off}；{project}"
    )


def sale_out_joint_update(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    run = _Run(env, spec)
    state = _State()
    try:
        result = _run_body(run, state)
    except _NotApplicable as exc:
        result = ("N/A", str(exc)[:240])
    except (_Fail, KeyError, RuntimeError, ValueError) as exc:
        result = ("FAIL", str(exc)[:240])
    problems = [_reconcile(run, state), run.cleanup()]
    problems.extend(_gone(run, out) for out in sorted(state.outs))
    bad = "；".join(item for item in problems if item)
    if not bad:
        return result
    head = result[1] + "；" if result[0] == "FAIL" else ""
    return "FAIL", (head + "清理：" + bad)[:240]


SALE_OUT_JOINT_OPS = {"sale_out_joint_update": sale_out_joint_update}
_ROUTES = (_CREATE, _VERIFY, _GEN, _UPDATE, _DELETE)


def sale_out_joint_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="sale_out_joint_update", id_from="none")
    title = (
        "销售出库单（参照发货单）复合修改：出库单与发货单同改日期、加减数量同一事务（预演不落库、幂等重放），"
        "后一步被 U8 拒绝时整笔回滚（发货日期、ufts 不变），已审核的带 reverify 先弃审改完再审核、带 unverify 改完不审核，可同时换项目，"
        "库存或销售已结账月份 409"
    )
    return [CaseSpec("sale-out-joint-update", title, (), (step,), True, tags=_SALE_TAGS, routes=_ROUTES)]
