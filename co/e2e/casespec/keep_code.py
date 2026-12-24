"""修改时改单号（vouchers/update：销售出库单 head.ccode、发货单 head.cdlcode、销售发票 head.csbvcode，保持原号）。

keep-code-sale-out：挑不管货位的仓库里可用量 >= 4 的可销售简单存货（dispatch_add_sql.pick_sql），自建 1 行销售订单并审核，
  参照生成发货单并审核，参照发货单生成出库单 A、记下它的单号后删掉，再生成出库单 B → 改单号：
  编号规则为完全自动编号时只核对 409 code_auto_only、单号不变 →
  否则：含「|」的单号 400、单号不变 → 同表另一张单据的单号 409 code_taken、单号不变（没有别的单据时跳过）→
  预演 200、dry_run=true、单号不变 → 正式（带幂等键）改成 A 的单号 200，响应 code 与库里单号都是它，
  编号历史（VoucherHistory）和各行数量、金额与改之前相同，
  系统条码（表头 csysbarcode、表体 cbsysbarcode）里不再有 B 的单号、表头条码有 A 的单号 → 同一幂等键重放 200 →
  再给同一个单号（不改）200 → 审核 → 已审核再改 409 state_mismatch、单号不变 → 弃审。
keep-code-dispatch：同样自建订单，参照生成发货单 D1（不审核）、记下单号后删掉，再生成 D2 → 改单号各步同上（cdlcode）→
  审核 D2，参照 D2 生成销售出库单（表头 cBusCode、各行 cbdlcode 都是改回的单号）再删掉 → 已审核再改 409 → 清理。
keep-code-sale-invoice：同样自建订单、已审核的发货单，参照生成销售发票 I1（不复核）、记下单号后删掉，再生成 I2 → 改单号各步同上（csbvcode）→
  复核、应收审核 I2，应收往来明细按改回的单号登记 → 已复核再改 409 → 应收弃审、弃复 → 清理。
  专用发票（26，卡片 07）为完全自动编号时改用普通发票（27，卡片 13）；两种都是完全自动时只核对 409。
  弃复后 U8 不回退发货行的已复核开票数量，删除发票可能 409：这时连同发货单、订单留给快照还原（同 sale-red-from-blue）。
按建的倒序清理（删出库 → 弃审删发货单 → 弃审删订单）。步骤 kind 为 "custom"，sql_name 是操作名（KEEP_CODE_OPS 并入 ops_run）。
挑不到数据记 N/A。
"""

from __future__ import annotations

import os

from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.keep_code_sql import (
    head_sql,
    history_sql,
    invoice_ar_sql,
    line_bars_sql,
    lines_sql,
    other_code_sql,
    out_source_code_sql,
    rule_sql,
)
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import (
    _SALE_TAGS,
    _dispatch,
    _Fail,
    _guard,
    _NotApplicable,
    _Run,
    _sale_order,
    _sale_out,
)
from co.e2e.casespec.stock_plus_sql import disp_line_sql, safe_lot, so_line_sql

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_UPDATE = "/v1/vouchers/update"
_QTY = 2
_FIELD = {"sale_out": "ccode", "dispatch": "cdlcode", "sale_invoice": "csbvcode"}


def _head(run: _Run, kind: str, doc: int) -> list[str]:
    """库里的表头：[单号, 审核人, 表头系统条码]。"""
    parts = run.cell(head_sql(kind, str(doc))).split("|", 2)
    if len(parts) != 3 or not parts[0]:
        raise _Fail(f"{kind} {doc} 表头读不出")
    return parts


def _code(run: _Run, kind: str, doc: int) -> str:
    return _head(run, kind, doc)[0]


def _body(kind: str, doc: int, code: str) -> dict:
    return {"type": kind, "id": doc, "head": {_FIELD[kind]: code}}


def _expect(run: _Run, body: dict, want: tuple[int, str], keep: str) -> None:
    """请求应被拒绝（状态、错误码），库里单号仍是 keep。"""
    status, payload = run.send(_UPDATE, body)
    if status != want[0] or (want[1] and payload.get("code") != want[1]):
        raise _Fail(f"改单号应 {want[0]} {want[1]}，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])
    got = _code(run, body["type"], body["id"])
    if got != keep:
        raise _Fail(f"被拒绝后单号应仍为 {keep}，实际 {got}")


def _auto(run: _Run, kind: str, vt: str = "") -> bool:
    return run.cell(rule_sql(kind, vt)) in ("", "0|0")


def _refusals(run: _Run, kind: str, doc: int, now: str) -> str:
    _expect(run, _body(kind, doc, "DEMO|1"), (400, ""), now)
    other = run.cell(other_code_sql(kind, str(doc)))
    if not other:
        return "含「|」400；没有别的单据，未测占用"
    _expect(run, _body(kind, doc, other), (409, "code_taken"), now)
    return f"含「|」400、他单单号 {other} 409 code_taken"


def _dry(run: _Run, body: dict, now: str) -> None:
    payload = run.ok(_UPDATE, {**body, "dry_run": True}, "预演改单号")
    if payload.get("dry_run") is not True:
        raise _Fail("预演响应应带 dry_run=true")
    got = _code(run, body["type"], body["id"])
    if got != now:
        raise _Fail(f"预演后单号应仍为 {now}，实际 {got}")


def _bars_problem(run: _Run, kind: str, doc: int, old: str, new: str) -> str:
    """系统条码的单号段（「||前缀|单号|行号」的第四段）不再是原单号；表头条码非空时是新单号。"""
    head = _head(run, kind, doc)[2]
    for bar in [head, *run.cells(line_bars_sql(kind, str(doc)))]:
        if bar.split("|")[3:4] == [old]:
            return f"系统条码仍含原单号：{bar}"[:200]
    if head and head.split("|")[3:4] != [new]:
        return f"表头系统条码 {head} 没有新单号 {new}"[:200]
    return ""


def _write(run: _Run, body: dict, now: str) -> None:
    kind, doc, want = body["type"], body["id"], body["head"][_FIELD[body["type"]]]
    keyed = {**body, "idempotency_key": "e2e-keep-" + os.urandom(8).hex()}
    for what in ("改单号（带幂等键）", "同一幂等键重放"):
        payload = run.ok(_UPDATE, keyed, what)
        if payload.get("id") != doc or payload.get("code") != want:
            raise _Fail(f"{what}应返回 {doc} / {want}，实际 {payload.get('id')} / {payload.get('code')}")
        got = _code(run, kind, doc)
        if got != want:
            raise _Fail(f"{what}后库里单号应为 {want}，实际 {got}")
    problem = _bars_problem(run, kind, doc, now, want)
    if problem:
        raise _Fail(problem)
    run.ok(_UPDATE, body, "再给同一个单号")


def _keep(run: _Run, kind: str, doc: int, old: str, vt: str = "") -> tuple[bool, str]:
    """把 doc 的单号改成 old。返回（是否真的改了，说明）；编号规则为完全自动时只核对拒绝。"""
    now = _code(run, kind, doc)
    if now == old:
        raise _Fail(f"重新生成的单据与删掉的单据同号 {now}，测不了改单号")
    body = _body(kind, doc, old)
    if _auto(run, kind, vt):
        _expect(run, body, (409, "code_auto_only"), now)
        return False, f"编号规则为完全自动编号：改单号 409 code_auto_only，单号仍为 {now}"
    refused = _refusals(run, kind, doc, now)
    before = _kept_state(run, kind, doc, vt)
    _dry(run, body, now)
    _write(run, body, now)
    if _kept_state(run, kind, doc, vt) != before:
        raise _Fail("改单号后编号历史或明细行的数量、金额变了")
    return True, f"{now}→{old}（预演不改、幂等重放、条码换段、同号不改）；{refused}"


def _kept_state(run: _Run, kind: str, doc: int, vt: str) -> tuple[list[str], list[str]]:
    """改单号前后应不变的：编号历史（种子|流水号）、各行数量与金额。"""
    return run.cells(history_sql(kind, vt)), run.cells(lines_sql(kind, str(doc)))


def _verified_refused(run: _Run, kind: str, doc: int, old: str) -> None:
    """已审核再改 409 state_mismatch，单号不变。调用前已审核。"""
    _expect(run, _body(kind, doc, "DEMO-001"), (409, "state_mismatch"), old)


def _pick(run: _Run) -> list[str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货")
    return parts


def _out_body(run: _Run) -> tuple[str, str]:
    parts = _pick(run)
    so = _sale_order(run, parts, _QTY)
    dl, line = _dispatch(run, so, safe_lot(parts[5]), _QTY, "")
    first = _sale_out(run, dl, line, [(_QTY, "", "")])
    old = _code(run, "sale_out", first)
    run.settle(1)  # 删掉出库单 A
    out = _sale_out(run, dl, line, [(_QTY, "", "")])
    done, note = _keep(run, "sale_out", out, old)
    if not done:
        return "PASS", f"出库单 {out}：{note}"
    run.ok(_VERIFY, {"type": "sale_out", "id": out, "action": "verify"}, "审核销售出库单")
    run.unverify("sale_out", out)
    _verified_refused(run, "sale_out", out, old)
    run.settle(1)
    return "PASS", f"出库单 {out}：{note}；已审核再改 409"


def _new_dispatch(run: _Run, so: int, wh: str) -> int:
    line = {"source_line_id": int(run.cell(so_line_sql(str(so))) or 0), "quantity": _QTY, "cWhCode": wh}
    body = {"type": "dispatch", "id": so, "head": {"cWhCode": wh, "dDate": run.env.today}, "lines": [line]}
    dl = run.made(_GEN, body, "参照订单生成发货单")
    run.drop("dispatch", dl)
    return dl


def _dl_body(run: _Run) -> tuple[str, str]:
    parts = _pick(run)
    wh = safe_lot(parts[5])
    so = _sale_order(run, parts, _QTY)
    first = _new_dispatch(run, so, wh)
    old = _code(run, "dispatch", first)
    run.settle(1)  # 删掉发货单 D1
    dl = _new_dispatch(run, so, wh)
    done, note = _keep(run, "dispatch", dl, old)
    if not done:
        return "PASS", f"发货单 {dl}：{note}"
    run.ok(_VERIFY, {"type": "dispatch", "id": dl, "action": "verify"}, "审核发货单")
    run.unverify("dispatch", dl)
    out = _sale_out(run, dl, run.cell(disp_line_sql(str(dl))), [(_QTY, "", "")])
    source = run.cell(out_source_code_sql(str(out)))
    if source != f"{old}|{old}":
        raise _Fail(f"出库单记下的发货单号（表头|行）应为 {old}，实际 {source}")
    run.settle(1)  # 删掉出库单
    _verified_refused(run, "dispatch", dl, old)
    return "PASS", f"发货单 {dl}：{note}；改号后审核并生成出库单 {out}；已审核再改 409"


def _new_invoice(run: _Run, dl: int, line: str, vt: str) -> int:
    body = {"type": "sale_invoice", "id": dl, "head": {"cvouchtype": vt}, "lines": [{"source_line_id": int(line), "quantity": _QTY}]}
    inv = run.made(_GEN, body, "参照发货单生成销售发票")
    run.drop("sale_invoice", inv)
    return inv


def _inv_body(run: _Run) -> tuple[str, str]:
    parts = _pick(run)
    so = _sale_order(run, parts, _QTY)
    dl, line = _dispatch(run, so, safe_lot(parts[5]), _QTY, "")
    vt = "27" if _auto(run, "sale_invoice", "26") else "26"
    first = _new_invoice(run, dl, line, vt)
    old = _code(run, "sale_invoice", first)
    run.settle(1)  # 删掉发票 I1
    inv = _new_invoice(run, dl, line, vt)
    done, note = _keep(run, "sale_invoice", inv, old, vt)
    if not done:
        return "PASS", f"销售发票 {inv}（{vt}）：{note}"
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "verify"}, "复核发票")
    run.unverify("sale_invoice", inv)
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_verify"}, "应收审核")
    run.undo.append((_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_unverify"}, "应收弃审"))
    if run.cell(invoice_ar_sql(str(inv))) in ("", "0"):
        raise _Fail(f"应收审核后往来明细里没有单号 {old} 的原始行")
    _verified_refused(run, "sale_invoice", inv, old)
    run.settle(2)  # 应收弃审、弃复
    left = _drop_reviewed(run)
    return "PASS", f"销售发票 {inv}（{vt}）：{note}；改号后复核、应收审核，往来明细按新单号登记；已复核再改 409{left}"


def _drop_reviewed(run: _Run) -> str:
    """删除复核过又弃复的发票。U8 没有回退已复核开票数量时 409，连同发货单、订单留给快照还原。"""
    route, extra, what = run.undo.pop()
    status, payload = run.send(route, extra)
    if status == 200:
        return ""
    if status == 409 and payload.get("code") == "state_mismatch":
        run.undo.clear()
        return "；弃复后删除 409，留给快照还原"
    raise _Fail(f"{what} {extra['id']}：{status} {payload.get('message')}"[:240])


def keep_code_sale_out(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _out_body)


def keep_code_dispatch(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _dl_body)


def keep_code_sale_invoice(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _inv_body)


KEEP_CODE_OPS = {
    "keep_code_sale_out": keep_code_sale_out,
    "keep_code_dispatch": keep_code_dispatch,
    "keep_code_sale_invoice": keep_code_sale_invoice,
}
_INV_TAGS = _SALE_TAGS | frozenset(("new:sale_invoice", "w:sale_invoice"))
_ROUTES = (_CREATE, _VERIFY, _GEN, _UPDATE, _DELETE)


def keep_code_cases() -> list[CaseSpec]:
    out = Step("custom", sql_name="keep_code_sale_out", id_from="none")
    dl = Step("custom", sql_name="keep_code_dispatch", id_from="none")
    inv = Step("custom", sql_name="keep_code_sale_invoice", id_from="none")
    out_title = (
        "未审核销售出库单（参照发货单）改单号 ccode：删掉出库单再生成，把新单改回旧单号；完全自动编号 409 code_auto_only，"
        "含「|」400、他单单号 409 code_taken，预演不改，正式改号后库里单号与系统条码一致、幂等重放、同号不改，已审核再改 409"
    )
    dl_title = (
        "未审核发货单改单号 cdlcode：删掉发货单再生成，把新单改回旧单号；拒绝、预演、正式改号与条码核对同出库单，"
        "改号后审核并能生成销售出库单，已审核再改 409"
    )
    inv_title = (
        "未复核蓝字销售发票改单号 csbvcode：删掉发票再生成，把新票改回旧单号；拒绝、预演、正式改号与条码核对同出库单，"
        "改号后复核、应收审核，往来明细按新单号登记，已复核再改 409"
    )
    return [
        CaseSpec("keep-code-sale-out", out_title, (), (out,), True, tags=_SALE_TAGS, routes=_ROUTES),
        CaseSpec("keep-code-dispatch", dl_title, (), (dl,), True, tags=_SALE_TAGS, routes=_ROUTES),
        CaseSpec("keep-code-sale-invoice", inv_title, (), (inv,), True, tags=_INV_TAGS, routes=_ROUTES),
    ]
