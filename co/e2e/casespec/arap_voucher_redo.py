"""应收凭证重做 `ar-voucher-redo`（arap/voucher/redo）与拒绝用例。

ar-voucher-redo：用例自己建单据（同 ar-voucher-income：两个仓库各一张发货单合开一张两行的销售发票，复核、应收审核）→ CO 制单
（两行同一存货：本单内合并，往来分录 1 条、两行收入 1 条，同 U8，不看 bYPzKMHB）→ 预演重做（只改摘要）：响应是预演、凭证号和外部业务号不变、hand_edited 为假、前后分录除摘要外相同，凭证、GL_CodeRemark、
往来明细和总账外部业务号计数的指纹预演前后不变 → 正式重做（同样只改摘要，带预演的 rows_hash）：凭证号不变、借贷合计和往来行不变、
整张摘要已改、来源列与 U8 制单逐列一致（parity_sql）、往来明细指向本凭证 → 用旧的 rows_hash 再提交 409 →
按发票行改写收入科目（挑一个与默认科目同一级、末级的其他收入科目，挑不到只记说明）再重做：凭证号不变（收入拆成两行，行数可以变）、
借贷合计和往来行不变、出现该科目的贷方行、hand_edited 为假（CO 做的凭证没有 U8 客户端的修改痕迹）、来源列逐列一致、
有计量单位的收入科目数量 = 发票行数量 → 只改摘要再重做一次（不给 income_accounts）：现在的科目沿用（reset_lines 为空，不空时按行号报；
current_accounts 有改写的行，或两行相同时 pooled_accounts 成组含该行和改写的科目；前后分录除摘要外相同）→ repair: true 在正常凭证上什么也不做（指纹不变、after = before、repaired 为假）→
总账审核这张凭证后预演重做 409，detail 带 before、rows_hash（审核被拒时只记说明），弃审 → 取消制单成功、凭证和往来明细里
不再有该外部业务号 → 应收弃审、弃复、删除发票（删除 409 时留给快照还原）。挑不到数据记 N/A。合并开关开（905）和关（912）都适用。
ar-voucher-redo-refuse：挑一张收款单生成的应收凭证（未审核、期间未结账），预演重做 409「只能重做销售发票生成的凭证」；挑不到 N/A。
ar-voucher-redo-bad：flag=AP、type=purchase_invoice、外部业务号前缀与 flag 不一致、expect 不是 64 位十六进制、repair 与 digest 同给
都是登录前 400。

步骤 kind 为 "custom"，sql_name 是操作名（VOUCHER_REDO_OPS 并入 ops_run）；SQL 在 arap_voucher_redo_sql。
"""

from __future__ import annotations

import re

from co.e2e.casespec.arap_voucher_income import _finish, _invoice, _written_qty, merged_shape
from co.e2e.casespec.arap_voucher_income_sql import account_sql, left_sql, pick_sql
from co.e2e.casespec.arap_voucher_redo_sql import (
    account_rows_sql,
    digest_sql,
    key_sql,
    other_pick_sql,
    parity_sql,
    state_sql,
    totals_sql,
)
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _SALE_TAGS, _Fail, _guard, _Run

_VERIFY = "/v1/vouchers/verify"
_VOUCHER = "/v1/arap/voucher"
_DROP = "/v1/arap/voucher/delete"
_REDO = "/v1/arap/voucher/redo"
_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_DELETE = "/v1/vouchers/delete"
_GL_VERIFY = "/v1/gl/vouchers/verify"
_GL_UNVERIFY = "/v1/gl/vouchers/unverify"
_DIGEST = "CO桥回归重做"
_DIGEST2 = "CO桥回归重做沿用"
_HASH = re.compile(r"^[0-9a-f]{64}\Z")
_SAME = ("account", "debit", "credit", "qty", "customer", "item")


def _redo_body(pz: str, **extra) -> dict:
    return {"flag": "AR", "type": "sale_invoice", "pz_id": pz, **extra}


def _made(run: _Run, inv: int, **extra: object) -> tuple[str, dict]:
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_verify"}, "应收审核")
    run.undo.append((_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_unverify"}, "应收弃审"))
    made = run.ok(_VOUCHER, {"flag": "AR", "type": "sale_invoice", "id": inv, **extra}, "制单")
    pz = str(made.get("pz_id") or "")
    if not pz.startswith("AR"):
        raise _Fail("制单响应没有外部业务号")
    run.undo.append((_DROP, {"flag": "AR", "pz_id": pz}, "取消制单"))
    return pz, made


def _same_but_digest(payload: dict, digest: str = _DIGEST) -> str | None:
    before, after = payload.get("before") or [], payload.get("after") or []
    if len(before) != len(after) or not before:
        return f"只改摘要时前后分录行数应相同，实际 {len(before)} / {len(after)}"
    for old, new in zip(before, after, strict=True):
        if any(old.get(name) != new.get(name) for name in _SAME):
            return f"只改摘要时第 {old.get('inid')} 行分录不应变化：{old} → {new}"[:240]
        if new.get("digest") != digest:
            return f"第 {new.get('inid')} 行摘要应为 {digest}，实际 {new.get('digest')}"
    return None


def _check_dry(run: _Run, pz: str, made: dict) -> str:
    """预演只改摘要：形状、前后对比，以及预演前后的指纹不变。返回预演的 rows_hash。"""
    before = run.cell(state_sql(pz))
    dry = run.ok(_REDO, _redo_body(pz, digest=_DIGEST, dry_run=True), "预演重做（只改摘要）")
    after = run.cell(state_sql(pz))
    voucher = dry.get("voucher") or {}
    if dry.get("dry_run") is not True or voucher.get("pz_id") != pz or voucher.get("no") != (made.get("voucher") or {}).get("no"):
        raise _Fail(f"预演应带 dry_run、原凭证号和外部业务号，实际 {voucher}"[:240])
    if dry.get("hand_edited") is not False:
        raise _Fail("CO 按发票制的凭证预演重做时 hand_edited 应为假")
    problem = _same_but_digest(dry)
    if problem:
        raise _Fail(problem)
    if before != after:
        raise _Fail(f"预演前后凭证 / 往来明细 / 外部业务号计数的指纹不同：{before} → {after}（预演不应写入）")
    rows_hash = str(dry.get("rows_hash") or "")
    if _HASH.fullmatch(rows_hash) is None:
        raise _Fail("预演的 rows_hash 应是 64 位十六进制")
    return rows_hash


def _check_written(run: _Run, pz: str, held: tuple[str, str], what: str) -> None:
    """held：（凭证键 年|期间|类别|凭证号，借贷合计和往来行的指纹）。凭证号不变（行数可以变：改写收入科目会拆行）。"""
    key, totals = held
    if run.cell(key_sql(pz)) != key:
        raise _Fail(f"{what}后凭证号变了：{key} → {run.cell(key_sql(pz))}（应原号保存）")
    if run.cell(totals_sql(pz)) != totals:
        raise _Fail(f"{what}后借贷合计或往来行变了：{totals} → {run.cell(totals_sql(pz))}")
    parity = run.cell(parity_sql(pz))
    if parity != "0":
        raise _Fail(f"{what}后来源列 / U8 制单列 / 往来明细指向的问题数为 {parity}，应为 0")


def _digest_only(run: _Run, pz: str, held: tuple[str, str], rows_hash: str) -> dict:
    payload = run.ok(_REDO, _redo_body(pz, digest=_DIGEST, expect={"rows_hash": rows_hash}), "重做（只改摘要）")
    _check_written(run, pz, held, "只改摘要重做")
    if run.cell(digest_sql(pz, _DIGEST)) != "0":
        raise _Fail("只改摘要重做后凭证行的摘要没有全部改成新摘要")
    if _HASH.fullmatch(str(payload.get("after_hash") or "")) is None or payload.get("repaired") is True:
        raise _Fail("正式重做应带 after_hash、repaired 为假")
    status, refused = run.send(_REDO, _redo_body(pz, digest=_DIGEST, expect={"rows_hash": rows_hash}))
    detail = refused.get("detail") or {}
    if status != 409 or detail.get("reason") != "stale":
        raise _Fail(f"用旧的 rows_hash 再提交应 409 stale，实际 {status} {refused.get('code')} {detail.get('reason')}")
    return payload


def _split(run: _Run, pz: str, held: tuple[str, str], made: dict, after_hash: str) -> tuple[str, str, str]:
    """改写第一行发票的收入科目再重做。返回（说明、改写的发票行、改写到的科目）；挑不到改写科目时后两项为空。"""
    income = sorted((row for row in made.get("income_lines") or [] if isinstance(row, dict)), key=lambda row: row.get("line_id") or 0)
    defaults = tuple(str(row.get("default_account") or "") for row in income)
    if len(income) != 2 or not all(defaults):
        raise _Fail(f"制单响应的 income_lines 应是两行、带默认科目，实际 {income}"[:240])
    year = run.env.today[:4]
    target = run.cell(account_sql(year, defaults[0][:4], defaults)) or run.cell(account_sql(year, "60", defaults))
    if not target:
        return f"科目表里找不到 {defaults[0]} 之外的收入科目，未做改写科目的重做", "", ""
    line = str(income[0].get("line_id"))
    body = _redo_body(pz, income_accounts={line: target}, expect={"rows_hash": after_hash})
    payload = run.ok(_REDO, body, "重做（改写收入科目）")
    _check_written(run, pz, held, "改写收入科目重做")
    if run.cell(account_rows_sql(pz, target)) in ("", "0"):
        raise _Fail(f"改写收入科目重做后凭证里没有科目 {target} 的贷方行")
    if payload.get("hand_edited") is not False:
        raise _Fail("CO 做的凭证没有 U8 客户端修改痕迹，hand_edited 应为假")
    qty_problem, qty_note = _written_qty(run, pz, payload)
    if qty_problem:
        raise _Fail(qty_problem)
    return f"发票行 {line} 改到 {target}，{qty_note}", line, target


def _keep(run: _Run, pz: str, held: tuple[str, str], line: str, target: str) -> str:
    """改写之后只改摘要再重做（不给 income_accounts）：各行沿用现在的科目，改写的那行仍是 target。"""
    payload = run.ok(_REDO, _redo_body(pz, digest=_DIGEST2), "重做（改写后只改摘要）")
    reset = payload.get("reset_lines")
    if reset != []:
        # 认不出现在科目的行会按 U8 科目设置取（是真缺口），先按行号报出来，不等它变成分录行数对不上。
        raise _Fail(f"改写后只改摘要重做，这些发票行认不出现在的收入科目、被按 U8 科目设置重置：reset_lines={reset}"[:240])
    _check_written(run, pz, held, "改写后只改摘要重做")
    problem = _same_but_digest(payload, _DIGEST2)
    if problem:
        raise _Fail("改写后只改摘要重做，科目应沿用：" + problem)
    if not _kept_at(payload, line, target):
        raise _Fail(f"current_accounts 应有 {line}: {target}（或 pooled_accounts 里含该行和该科目），实际 "
                    f"{payload.get('current_accounts')} {payload.get('pooled_accounts')}"[:240])
    if run.cell(account_rows_sql(pz, target)) in ("", "0"):
        raise _Fail(f"只改摘要重做后科目 {target} 的贷方行不见了（没给的行应沿用现在的科目）")
    return "改写后只改摘要重做沿用了现在的科目"


def _kept_at(payload: dict, line: str, target: str) -> bool:
    """改写的行现在在 target 上：current_accounts 里是它；或这行与金额、数量相同的行成组（pooled_accounts，用例的两行发票相同，
    改写一行后两行落在两个科目上，分不出哪行是哪个科目），组里有该行、科目里有 target。"""
    if (payload.get("current_accounts") or {}).get(line) == target:
        return True
    for pool in payload.get("pooled_accounts") or []:
        if isinstance(pool, dict) and line in {str(one) for one in pool.get("lines") or []} and target in (pool.get("accounts") or []):
            return True
    return False


def _repair_noop(run: _Run, pz: str, kind: str = "sale_invoice") -> str:
    before = run.cell(state_sql(pz))
    payload = run.ok(_REDO, _redo_body(pz, type=kind, repair=True), "repair（正常凭证）")
    if run.cell(state_sql(pz)) != before:
        raise _Fail("正常凭证上 repair 不应改动任何东西")
    if payload.get("repaired") is not False or payload.get("after") != payload.get("before"):
        raise _Fail("正常凭证上 repair 应 repaired 为假、after 与 before 相同")
    if payload.get("after_hash") != payload.get("rows_hash"):
        raise _Fail("repair 的 after_hash 应等于 rows_hash")
    return "正常凭证 repair 什么也不做"


def _refused(run: _Run, pz: str, made: dict) -> str:
    """总账审核后预演重做 409，detail 带只读视图；审核被拒（如制单人不能审核自己的凭证）只记说明。最后弃审。"""
    voucher = made.get("voucher") or {}
    ident = {"period": voucher.get("period"), "sign": voucher.get("sign"), "no": voucher.get("no")}
    status, payload = run.send(_GL_VERIFY, ident)
    if status != 200:
        return f"总账审核被拒（{status} {payload.get('code')}），未核对拒绝时的只读视图"
    run.undo.append((_GL_UNVERIFY, ident, "总账弃审"))
    status, refused = run.send(_REDO, _redo_body(pz, dry_run=True))
    detail = refused.get("detail") or {}
    if status != 409 or not detail.get("before") or _HASH.fullmatch(str(detail.get("rows_hash") or "")) is None:
        raise _Fail(f"已审核凭证预演重做应 409 且 detail 带 before、rows_hash，实际 {status} {refused.get('code')} {list(detail)}"[:240])
    run.settle(1)
    return "已审核凭证 409 带只读视图"


def _body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 7)
    if parts is None:
        return "N/A", "账套挑不到在两个仓库里可用量都 >= 2 的可销售简单存货"
    inv, lines = _invoice(run, parts)
    pz, made = _made(run, inv)
    shape = merged_shape(made, lines, "制单")
    held = (run.cell(key_sql(pz)), run.cell(totals_sql(pz)))
    rows_hash = _check_dry(run, pz, made)
    first = _digest_only(run, pz, held, rows_hash)
    split, line, target = _split(run, pz, held, made, str(first.get("after_hash") or ""))
    notes = [split]
    if target:
        notes.append(_keep(run, pz, held, line, target))
    notes.append(_repair_noop(run, pz))
    notes.append(_refused(run, pz, made))
    run.settle(1)
    if run.cell(left_sql(pz)) != "0":
        raise _Fail(f"重做后取消制单仍有行引用外部业务号 {pz}")
    note = f"发票 {inv} 制单 {pz}（{held[0]}，{shape}）：预演不留痕；只改摘要原号重做、来源列一致、旧 rows_hash 409；" + "；".join(notes) + "；取消制单清干净"
    return _finish(run, inv, note)


def voucher_redo(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


def _refuse_body(run: _Run) -> tuple[str, str]:
    pz = run.cell(other_pick_sql())
    if not pz:
        return "N/A", "账套挑不到未审核、期间未结账的收款单凭证"
    status, payload = run.send(_REDO, _redo_body(pz, dry_run=True))
    message = str(payload.get("message") or "")
    if status != 409 or payload.get("code") != "state_mismatch" or "销售发票" not in message:
        raise _Fail(f"收款单凭证 {pz} 预演重做应 409「只能重做销售发票生成的凭证」，实际 {status} {payload.get('code')} {message}"[:240])
    return "PASS", f"收款单凭证 {pz} 预演重做 409：{message}"[:240]


def voucher_redo_refuse(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _refuse_body)


_BAD_BODIES = (
    ("flag=AP", {"flag": "AP", "type": "sale_invoice", "pz_id": "AP0000000000001"}),
    ("采购发票", {"flag": "AR", "type": "purchase_invoice", "pz_id": "AR0000000000001"}),
    ("前缀不一致", {"flag": "AR", "type": "sale_invoice", "pz_id": "AP0000000000001"}),
    ("expect 不合法", {"flag": "AR", "type": "sale_invoice", "pz_id": "AR0000000000001", "expect": {"rows_hash": "x"}}),
    ("repair 与 digest 同给", {"flag": "AR", "type": "sale_invoice", "pz_id": "AR0000000000001", "repair": True, "digest": "x"}),
)


def _bad_body(run: _Run) -> tuple[str, str]:
    for what, body in _BAD_BODIES:
        status, payload = run.send(_REDO, body)
        if status != 400 or payload.get("code") != "bad_request":
            raise _Fail(f"{what} 应登录前 400，实际 {status} {payload.get('code')}")
    return "PASS", "flag=AP、采购发票、前缀不一致、expect 不合法、repair 与 digest 同给都是 400"


def voucher_redo_bad(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _bad_body)


VOUCHER_REDO_OPS = {
    "ar_voucher_redo": voucher_redo,
    "ar_voucher_redo_refuse": voucher_redo_refuse,
    "ar_voucher_redo_bad": voucher_redo_bad,
}
_TAGS = _SALE_TAGS | frozenset(("new:sale_invoice", "w:sale_invoice", "gl", "new:gl:转"))
_ROUTES = (_CREATE, _VERIFY, _GEN, _VOUCHER, _REDO, _GL_VERIFY, _GL_UNVERIFY, _DROP, _DELETE)


def _case(name: str, title: str, op: str, tags: frozenset[str], routes: tuple[str, ...]) -> CaseSpec:
    step = Step("custom", sql_name=op, id_from="none")
    return CaseSpec(name, title, (), (step,), True, tags=tags, routes=routes)


def voucher_redo_cases() -> list[CaseSpec]:
    title = (
        "应收凭证重做：CO 制单后预演只改摘要不留痕；正式重做原号保存、来源列与 U8 制单一致、旧 rows_hash 409；"
        "改写收入科目再重做，再只改摘要时沿用现在的科目；正常凭证 repair 不动；已审核凭证 409 带只读视图；之后取消制单成功并清理"
    )
    refuse = "收款单生成的应收凭证不能按销售发票重做：预演 409"
    bad = "凭证重做 flag=AP、采购发票、外部业务号前缀不一致、expect 不合法、repair 与 digest 同给：登录前 400"
    return [
        _case("ar-voucher-redo", title, "ar_voucher_redo", _TAGS, _ROUTES),
        _case("ar-voucher-redo-refuse", refuse, "ar_voucher_redo_refuse", frozenset(("gl",)), (_REDO,)),
        _case("ar-voucher-redo-bad", bad, "ar_voucher_redo_bad", frozenset(("probe",)), (_REDO,)),
    ]
