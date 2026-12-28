"""应收凭证原地改正 e2e 用例：`ar-voucher-redo-rebuild` 与 `ar-voucher-fixed-no`。

ar-voucher-redo-rebuild：自建两行销售发票并制单 → 先经普通 redo 改摘要并改写收入科目 → 通道 SQL 拆成旧形态（2 条往来行、
  清 ccodecontrol / GL_CodeRemark、Ar_Detail ino_id=1..2 且 isignseq=NULL）→ 普通 redo 409「往来分录 1 行，原凭证 2 行」→
  rebuild 缺 expect / 缺 after_hash / repair+rebuild 400 → dry_run + rebuild 预览不留痕且恢复默认形态 →
  错 after_hash 409 stale → 正式 rebuild（带 rows_hash 与 after_hash）原号保存、制单人/日期/来源列/ino_id/isignseq/GL_CodeRemark
  全部恢复默认制单形态 → 取消制单并清理。
ar-voucher-fixed-no：自建两张销售发票并依次制单（得号 N 与 N+1）→ 取消第一张造出空号 N →
  在手工编号账套上校验拒绝（已存在 N+1、超 max+1、日期晚于后一张序时均 409），预演与正式落入空号 N；
  再把 N+1 改到次日并重造空号 N，验证「夹在前后邻之间但早于本期最大日期」在预演和正式均先由桥 409 state_mismatch 拒绝，
  日期等于本期最大日期时成功落入空号 N → 取消制单并清理；自动编号账套校验 409。

步骤 kind 为 "custom"，sql_name 是操作名（VOUCHER_INPLACE_OPS 并入 ops_run）；SQL 在 arap_voucher_inplace_sql。
"""

from __future__ import annotations

from dataclasses import replace
from datetime import date, timedelta

from co.e2e.casespec.arap_voucher_income import _finish, _invoice
from co.e2e.casespec.arap_voucher_income_sql import account_sql, left_sql, pick_sql
from co.e2e.casespec.arap_voucher_inplace_sql import (
    detail_remark_sql,
    maker_date_sql,
    manual_no_sql,
    reshape_old_0590_sql,
    sort_order_sql,
)
from co.e2e.casespec.arap_voucher_redo import _made, _redo_body
from co.e2e.casespec.arap_voucher_redo_sql import account_rows_sql, key_sql, parity_sql, state_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dispatch, _Fail, _guard, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import safe_lot

_VERIFY = "/v1/vouchers/verify"
_VOUCHER = "/v1/arap/voucher"
_DROP = "/v1/arap/voucher/delete"
_REDO = "/v1/arap/voucher/redo"
_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_DELETE = "/v1/vouchers/delete"
_ALT_DIGEST = "CO桥回归重建前改写"
_ZERO_HASH = "0" * 64


def _mutate_for_rebuild(run: _Run, pz: str, made: dict) -> tuple[str, str]:
    """用普通 redo 给第一行发票加按行摘要（不改写 Ar_Detail.cDigest），若找得到其他收入科目一并改写以拆行。"""
    income = sorted((r for r in made.get("income_lines") or [] if isinstance(r, dict)), key=lambda r: r.get("line_id") or 0)
    defaults = tuple(str(r.get("default_account") or "") for r in income)
    year = run.env.today[:4]
    target = ""
    if defaults and all(defaults):
        target = run.cell(account_sql(year, defaults[0][:4], defaults)) or run.cell(account_sql(year, "60", defaults))
    line_id = str(income[0]["line_id"])
    extra: dict = {"line_digests": {line_id: _ALT_DIGEST}}
    if target:
        extra["income_accounts"] = {line_id: target}
    run.ok(_REDO, _redo_body(pz, **extra), "先经普通 redo 改离默认形态")
    note = f"按行摘要并改写科目 {target}" if target else "按行摘要"
    return note, target


def _reshape_old_shape(run: _Run, pz: str, default_rows: int) -> int:
    """通道 SQL 拆成旧形态（2 条往来行、清 ccodecontrol 与 GL_CodeRemark、Ar_Detail.ino_id 1..2 且 isignseq=NULL）。"""
    raw = run.cell(reshape_old_0590_sql(pz))
    if not raw.isdigit() or int(raw) < default_rows + 1:
        raise _Fail(f"构造旧形态（2 条往来行）失败，SQL 返回 {raw!r}（默认行数 {default_rows}）")
    status, payload = run.send(_REDO, _redo_body(pz, dry_run=True))
    msg = str(payload.get("message") or "")
    if status != 409 or payload.get("code") != "state_mismatch" or "往来分录 1 行，原凭证 2 行" not in msg:
        raise _Fail(f"旧形态普通 redo 应 409「往来分录 1 行，原凭证 2 行」，实际 {status} {payload.get('code')} {msg}"[:240])
    return int(raw)


def _check_rebuild_bad(run: _Run, pz: str, rows_hash: str) -> None:
    cases = (
        ("rebuild 缺 expect", {"rebuild": True}),
        ("rebuild 缺 after_hash", {"rebuild": True, "expect": {"rows_hash": rows_hash}}),
        ("repair 与 rebuild 同给", {"repair": True, "rebuild": True}),
    )
    for label, extra in cases:
        status, payload = run.send(_REDO, _redo_body(pz, **extra))
        if status != 400 or payload.get("code") != "bad_request":
            raise _Fail(f"{label} 应 400 bad_request，实际 {status} {payload.get('code')}")


def _same_shape(got: list[dict], want: list[dict]) -> bool:
    if len(got) != len(want):
        return False
    keys = ("account", "digest", "debit", "credit", "customer", "item")
    return all(all(a.get(k) == b.get(k) for k in keys) for a, b in zip(got, want, strict=True))


def _verify_rebuilt(run: _Run, pz: str, want: tuple[str, str, int], alt_acct: str) -> None:
    want_key, want_meta, want_rows = want
    if run.cell(key_sql(pz)) != want_key or run.cell(maker_date_sql(pz)) != want_meta:
        raise _Fail(f"rebuild 后凭证键或制单人/日期/行数变化：{want_key}/{want_meta} → {run.cell(key_sql(pz))}/{run.cell(maker_date_sql(pz))}")
    if run.cell(parity_sql(pz)) != "0":
        raise _Fail(f"rebuild 后来源列/往来明细核对问题数非 0：{run.cell(parity_sql(pz))}")
    want_dr = f"2|2|2|{want_rows}"
    got_dr = run.cell(detail_remark_sql(pz))
    if got_dr != want_dr:
        raise _Fail(f"rebuild 后 Ar_Detail(ino_id/isignseq) 或 GL_CodeRemark 不符：want {want_dr} got {got_dr}")
    if alt_acct and run.cell(account_rows_sql(pz, alt_acct)) != "0":
        raise _Fail(f"rebuild 后旧改写科目 {alt_acct} 仍残留")


def _dry_rebuild(run: _Run, pz: str, want_lines: list[dict], old_rows: int) -> tuple[str, str]:
    fp_before = run.cell(state_sql(pz))
    dry = run.ok(_REDO, _redo_body(pz, rebuild=True, dry_run=True), "预演 rebuild")
    if dry.get("dry_run") is not True or dry.get("rebuild") is not True or run.cell(state_sql(pz)) != fp_before:
        raise _Fail("预演 rebuild 应返回 dry_run/rebuild 且不改动库状态")
    if len(dry.get("before") or []) != old_rows or not _same_shape(dry.get("after") or [], want_lines):
        raise _Fail(f"预演 rebuild 前后分录不符：before={len(dry.get('before') or [])} after={dry.get('after')}"[:240])
    rows_hash, after_hash = str(dry.get("rows_hash") or ""), str(dry.get("after_hash") or "")
    if len(rows_hash) != 64 or len(after_hash) != 64:
        raise _Fail("预演 rebuild 缺少 64 位 rows_hash 或 after_hash")
    return rows_hash, after_hash


def _check_stale_after(run: _Run, pz: str, rows_hash: str, after_hash: str) -> None:
    wrong = _ZERO_HASH if after_hash != _ZERO_HASH else "f" * 64
    status, payload = run.send(_REDO, _redo_body(pz, rebuild=True, expect={"rows_hash": rows_hash, "after_hash": wrong}))
    detail = payload.get("detail") or {}
    if status != 409 or payload.get("code") != "state_mismatch" or detail.get("reason") != "stale" or detail.get("after_hash") != after_hash:
        raise _Fail(f"错 after_hash 应 409 stale 并带新 after_hash，实际 {status} {payload.get('code')} {detail}"[:240])


def _rebuild_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 7)
    if parts is None:
        return "N/A", "账套挑不到在两个仓库里可用量都 >= 2 的可销售简单存货"
    inv, _lines = _invoice(run, parts)
    pz, made = _made(run, inv)
    want_key, want_meta = run.cell(key_sql(pz)), run.cell(maker_date_sql(pz))
    want_lines = [row for row in made.get("lines") or [] if isinstance(row, dict)]
    mut_note, alt_acct = _mutate_for_rebuild(run, pz, made)
    old_rows = _reshape_old_shape(run, pz, len(want_lines))
    rows_hash, after_hash = _dry_rebuild(run, pz, want_lines, old_rows)
    _check_rebuild_bad(run, pz, rows_hash)
    _check_stale_after(run, pz, rows_hash, after_hash)
    applied = run.ok(_REDO, _redo_body(pz, rebuild=True, expect={"rows_hash": rows_hash, "after_hash": after_hash}), "正式 rebuild")
    if applied.get("rebuild") is not True or applied.get("after_hash") != after_hash or not _same_shape(applied.get("after") or [], want_lines):
        raise _Fail("正式 rebuild 响应缺 rebuild、after_hash 不符或分录未恢复默认制单形态")
    _verify_rebuilt(run, pz, (want_key, want_meta, len(want_lines)), alt_acct)
    run.settle(1)
    if run.cell(left_sql(pz)) != "0":
        raise _Fail(f"rebuild 后取消制单仍有残留 {pz}")
    return _finish(run, inv, f"发票 {inv} 凭证 {pz}（{want_key}）：{mut_note}并拆成2条往来行后普通redo409，rebuild原号合并恢复默认形态与ino_id/isignseq/GL_CodeRemark")


def _single_invoice(run: _Run, so: int, wh: str) -> int:
    dl, line = _dispatch(run, so, wh, 1, "")
    inv = run.made(_GEN, {"type": "sale_invoice", "id": dl, "lines": [{"source_line_id": int(line), "quantity": 1}]}, "发货单生成销售发票")
    run.drop("sale_invoice", inv)
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "verify"}, "复核发票")
    run.unverify("sale_invoice", inv)
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_verify"}, "应收审核")
    run.undo.append((_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_unverify"}, "应收弃审"))
    return inv


def _day_before(today: str) -> str:
    """同月的前一天；当天是 1 日时返回空串（凭证日期不能晚于当天，用例需要同月的两天）。"""
    cur = date.fromisoformat(today)
    return (cur - timedelta(days=1)).isoformat() if cur.day > 1 else ""


def _expect_409(run: _Run, body: dict, label: str, needle: str) -> None:
    status, payload = run.send(_VOUCHER, body)
    msg = str(payload.get("message") or "")
    if status != 409 or payload.get("code") != "state_mismatch" or needle not in msg:
        raise _Fail(f"{label} 应 409 state_mismatch（含「{needle}」），实际 {status} {payload.get('code')} {msg}"[:240])


def _finish_two(run: _Run, note: str, status_tag: str = "PASS") -> tuple[str, str]:
    """清理两张发票的凭证、审核与单据；发票弃复后删除 409 时连同发货单、订单留给快照还原（同 _finish）。"""
    while run.undo:
        route, extra, what = run.undo.pop()
        status, payload = run.send(route, extra)
        if status == 200:
            continue
        if route == _DELETE and extra.get("type") == "sale_invoice" and status == 409:
            run.undo.clear()
            return status_tag, note + "；发票弃复后删除 409，连同发货单、订单留给快照还原"
        raise _Fail(f"{what}：{status} {payload.get('code')} {payload.get('message')}"[:240])
    return status_tag, note + "；凭证与单据已清理"


def _make_one(run: _Run, inv: int, label: str, voucher_date: str) -> tuple[str, int]:
    made = run.ok(_VOUCHER, {"flag": "AR", "type": "sale_invoice", "id": inv, "sign": "转", "voucher_date": voucher_date}, label)
    pz = str(made.get("pz_id") or "")
    no = int((made.get("voucher") or {}).get("no") or 0)
    run.undo.append((_DROP, {"flag": "AR", "pz_id": pz}, "取消" + label))
    return pz, no


def _drop_one(run: _Run, pz: str, label: str) -> None:
    run.ok(_DROP, {"flag": "AR", "pz_id": pz}, label)
    run.undo = [item for item in run.undo if item[1].get("pz_id") != pz]


def _fill_gap(run: _Run, inv_a: int, gap_no: int, voucher_date: str) -> str:
    body = {"flag": "AR", "type": "sale_invoice", "id": inv_a, "sign": "转", "voucher_date": voucher_date, "no": gap_no}
    dry = run.ok(_VOUCHER, {**body, "dry_run": True}, "预演制单进空号")
    if ((dry.get("detail") or {}).get("voucher") or {}).get("no") != gap_no:
        raise _Fail(f"预演指定 no 应返回 detail.voucher.no={gap_no}")
    gap = run.ok(_VOUCHER, body, "正式制单进空号")
    pz_gap = str(gap.get("pz_id") or "")
    run.undo.append((_DROP, {"flag": "AR", "pz_id": pz_gap}, "取消空号制单"))
    got_no = int((gap.get("voucher") or {}).get("no") or 0)
    if got_no != gap_no or not run.cell(key_sql(pz_gap)).endswith(f"|{gap_no}") or run.cell(parity_sql(pz_gap)) != "0":
        raise _Fail(f"指定空号制单回读不符：want no={gap_no} got={got_no} key={run.cell(key_sql(pz_gap))} parity={run.cell(parity_sql(pz_gap))}")
    return pz_gap


def _check_latest_date_refusal(run: _Run, invs: tuple[int, int], pzs: tuple[str, str], no_a: int, nxt: str) -> str:
    """将后邻改到次日 nxt 再造空号 no_a：验证早于本期最大日期（虽夹在前后邻之间）在预演和正式均由桥 409 拒绝，改用 nxt 成功。"""
    inv_a, inv_b = invs
    pz_b, pz_gap = pzs
    _drop_one(run, pz_b, "取消制单 B")
    _pz_b2, no_b2 = _make_one(run, inv_b, "次日制单 B", nxt)
    if no_b2 != no_a + 1:
        raise _Fail(f"次日重制单 B 应得号 {no_a + 1}，实际 {no_b2}")
    _drop_one(run, pz_gap, "取消空号凭证再造早日空号")
    early = {"flag": "AR", "type": "sale_invoice", "id": inv_a, "sign": "转", "voucher_date": run.env.today, "no": no_a}
    _expect_409(run, {**early, "dry_run": True}, "预演早于本期最新日期", "已制单的最新日期")
    _expect_409(run, early, "正式早于本期最新日期", "已制单的最新日期")
    return _fill_gap(run, inv_a, no_a, nxt)


def _fixed_no_body(run: _Run, nxt: str) -> tuple[str, str]:
    """run.env.today 是同月的前一天（单据日期与登录日期），nxt 是当天。"""
    parts = run.pick(pick_sql(), 7)
    if parts is None:
        return "N/A", "账套挑不到在两个仓库里可用量都 >= 2 的可销售简单存货"
    so = _sale_order(run, parts[:5], 2)
    inv_a = _single_invoice(run, so, safe_lot(parts[5]))
    inv_b = _single_invoice(run, so, safe_lot(parts[6]))
    pz_a, no_a = _make_one(run, inv_a, "制单 A", run.env.today)
    pz_b, no_b = _make_one(run, inv_b, "制单 B", run.env.today)
    if no_a <= 0 or no_b != no_a + 1:
        raise _Fail(f"连续制单应得连续号，实际 A={no_a} B={no_b}")
    _drop_one(run, pz_a, "取消制单 A 造出空号")
    if run.cell(manual_no_sql()) != "1":
        _expect_409(run, {"flag": "AR", "type": "sale_invoice", "id": inv_a, "sign": "转", "no": no_a}, "自动编号账套指定 no", "自动编号")
        return _finish_two(run, f"自动编号账套指定 no={no_a} 409 拒绝")
    base = {"flag": "AR", "type": "sale_invoice", "id": inv_a, "sign": "转"}
    _expect_409(run, {**base, "no": no_b}, "占用凭证号", "已存在")
    _expect_409(run, {**base, "no": no_b + 2}, "超过 max+1", "超过当前最大号 + 1")
    if run.cell(sort_order_sql()) != "1":
        return _finish_two(run, "账套未开启 bMakShtSort，无法验证序时拒绝", "N/A")
    _expect_409(run, {**base, "no": no_a, "voucher_date": nxt, "dry_run": True}, "日期晚于后一张序时拒绝", "不能晚于本期")
    pz_gap = _fill_gap(run, inv_a, no_a, run.env.today)
    pz_gap2 = _check_latest_date_refusal(run, (inv_a, inv_b), (pz_b, pz_gap), no_a, nxt)
    return _finish_two(run, f"空号 {no_a}（后邻 {no_b}）：占用/超max+1/晚于后一张/早于本期最新日期（预演与正式）均由桥409，同日与次日落号（{pz_gap2}）均一致")


def voucher_redo_rebuild(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _rebuild_body)


def voucher_fixed_no(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    before = _day_before(env.today)
    if not before:
        return "N/A", "当天是 1 日，同月没有前一天"
    return _guard(replace(env, today=before), spec, lambda run: _fixed_no_body(run, env.today))


VOUCHER_INPLACE_OPS = {
    "ar_voucher_redo_rebuild": voucher_redo_rebuild,
    "ar_voucher_fixed_no": voucher_fixed_no,
}
_TAGS = _SALE_TAGS | frozenset(("new:sale_invoice", "w:sale_invoice", "gl", "new:gl:转"))
_ROUTES = (_CREATE, _VERIFY, _GEN, _VOUCHER, _REDO, _DROP, _DELETE)


def _case(name: str, title: str, op: str) -> CaseSpec:
    return CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=_TAGS, routes=_ROUTES)


def voucher_inplace_cases() -> list[CaseSpec]:
    return [
        _case("ar-voucher-redo-rebuild", "应收凭证重建 rebuild：2条往来行旧形态普通redo409、缺expect/after_hash400、错after_hash409、正式原号合并恢复默认形态与来源列", "ar_voucher_redo_rebuild"),
        _case("ar-voucher-fixed-no", "应收制单指定凭证号 no：空号校验占用/超max+1/晚于后一张/早于本期最新日期(预演与正式)409，合规日期落入空号且来源列一致", "ar_voucher_fixed_no"),
    ]
