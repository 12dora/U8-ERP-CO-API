"""非五项核算设置下的存货核算 U8 组件前向路径用例（固定在 seed 通道）：

ia-post-u8-engine-moving：移动平均法下验证 period_end 未记账 409（50043）、on_uncosted refuse/skip、
  ia/post 与 period_end 预演（validate）及正式执行并还原。
ia-post-u8-engine-fifo：先进先出法下验证 ia/post 写 IA_ValuationAss 与 ia/period_end 预演/正式并还原。
ia-close-u8-engine：临时打开最后一个已结空月，走完非五项记账、期末处理、U8IARPASrv 结账与 reopen 409 并还原。
ia-undo-non5-refused：非五项反向 409（U8 没有可调用组件）与销售发票前向 409（尚未实测）并恢复选项。
"""

from __future__ import annotations

from dataclasses import dataclass, field

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.ia_post_sql import ia_month_sql
from co.e2e.casespec.ia_u8_engine_sql import (
    delete_val_ass_sql,
    delete_zero_summary_sql,
    pick_any_wh_sql,
    pick_closed_empty_month_sql,
    pick_open_month_sql,
    pick_wh_items_sql,
    rd08_posted_sql,
    set_estimate_sql,
    set_ia_p0_sql,
    set_sale_type_sql,
    set_value_style_sql,
    set_wh_style_sql,
    val_ass_sql,
)
from co.e2e.casespec.live_close import CLOSE_ROUTE, PERIOD_END_ROUTE, POST_ROUTE
from co.e2e.casespec.live_close_sql import ia_close_sql, ia_extra_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke
from co.e2e.casespec.tier2 import tier2_refused

_CREATE, _VERIFY, _DELETE = "/v1/vouchers/create", "/v1/vouchers/verify", "/v1/vouchers/delete"
_NO_COM = "U8 没有可调用组件，请在 U8 客户端操作"
_NOT_TEST = "桥没开第二级写入或账套不在 testAccounts 里（403 feature_disabled / test_account_only）"
_REOPEN_FOR_CLOSE = ("gl", "ar", "ap", "ia", "st")
_ERRORS = (KeyError, RuntimeError, ValueError)


def _send(env: Env, route: str, body: dict) -> tuple[int, dict]:
    fields = auth_fields(env)
    fields.update(body)
    return invoke(env.client, route, fields)


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _ints(env: Env, spec: CaseSpec, query: str, size: int) -> tuple[int, ...]:
    parts = first_cell(run_guarded(env, query, spec.name)).split("|")
    if len(parts) != size or not all(p.strip().isdigit() for p in parts):
        raise RuntimeError(f"回读格式不对：{parts}"[:120])
    return tuple(int(p) for p in parts)


def _cells(env: Env, spec: CaseSpec, query: str, size: int, allow_empty: int = -1) -> tuple[str, ...] | None:
    raw = first_cell(run_guarded(env, query, spec.name))
    if not raw:
        return None
    parts = tuple(p.strip() for p in raw.split("|"))
    ok = len(parts) == size and all(bool(p) or idx == allow_empty for idx, p in enumerate(parts))
    return parts if ok else None


@dataclass
class _Fixture:
    env: Env
    spec: CaseSpec
    year: int
    month: int
    p0_orig: int
    wh: str
    orig_style: str
    inv1: str
    inv2: str
    inv_uncosted: str
    in_rd: str
    out_rd: str
    in_id: int = 0
    out_id: int = 0
    uncosted_id: int = 0
    reopened_mods: list[str] = field(default_factory=list)
    closed_mods: list[str] = field(default_factory=list)
    style_changed: bool = False
    p0_changed: bool = False
    clean_val_ass: bool = False
    reopen_empty: bool = False

    def send(self, route: str, body: dict) -> tuple[int, dict]:
        return _send(self.env, route, body)

    def set_style(self, style: str) -> None:
        run_guarded(self.env, set_wh_style_sql(self.wh, style), self.spec.name)
        self.style_changed = style != self.orig_style

    def ensure_p0(self) -> None:
        if self.p0_orig == 0 and not self.p0_changed:
            run_guarded(self.env, set_ia_p0_sql(self.year, 1), self.spec.name)
            self.p0_changed = True

    def ia_state(self) -> tuple[int, ...]:
        return _ints(self.env, self.spec, ia_month_sql(self.year, self.month), 4)

    def val_state(self) -> tuple[int, ...]:
        return _ints(self.env, self.spec, val_ass_sql(self.wh, self.year, self.month), 3)

    def make_vouchers(self, with_uncosted: bool = False) -> str:
        d_in, d_out = f"{self.year:04d}-{self.month:02d}-10", f"{self.year:04d}-{self.month:02d}-15"
        in_lines = [
            {"cInvCode": self.inv1, "iQuantity": 20, "iUnitCost": 5.0, "iPrice": 100.0},
            {"cInvCode": self.inv2, "iQuantity": 20, "iUnitCost": 4.0, "iPrice": 80.0},
        ]
        out_lines = [{"cInvCode": self.inv1, "iQuantity": 5}, {"cInvCode": self.inv2, "iQuantity": 4}]
        self.in_id, err = _make_doc(self, "other_in", d_in, "IA组件测试入库", in_lines)
        if err:
            return err
        self.out_id, err = _make_doc(self, "other_out", d_out, "IA组件测试出库", out_lines)
        if err or not with_uncosted or not self.inv_uncosted:
            return err
        self.uncosted_id, err = _make_doc(
            self, "other_in", d_out, "IA组件无成本测试", [{"cInvCode": self.inv_uncosted, "iQuantity": 1}]
        )
        return err

    def drop_voucher(self, kind: str, doc_id: int, errors: list[str]) -> None:
        if doc_id <= 0:
            return
        st, pay = self.send(_VERIFY, {"type": kind, "id": doc_id, "action": "unverify"})
        if st != 200:
            errors.append(f"弃审 {kind} {doc_id}: {_brief(st, pay)}")
            return
        st, pay = self.send(_DELETE, {"type": kind, "id": doc_id})
        if st != 200:
            errors.append(f"删单 {kind} {doc_id}: {_brief(st, pay)}")

    def cleanup(self) -> list[str]:
        errors: list[str] = []
        if self.style_changed:
            run_guarded(self.env, set_wh_style_sql(self.wh, self.orig_style), self.spec.name)
            self.style_changed = False
        _cleanup_close_and_ia(self, errors)
        if self.clean_val_ass:
            run_guarded(self.env, delete_val_ass_sql(self.wh, self.year, self.month), self.spec.name)
        if self.reopen_empty:
            run_guarded(self.env, delete_zero_summary_sql(self.year, self.month), self.spec.name)
        for kind, doc_id in (("other_in", self.uncosted_id), ("other_out", self.out_id), ("other_in", self.in_id)):
            self.drop_voucher(kind, doc_id, errors)
        self.uncosted_id = self.out_id = self.in_id = 0
        if self.p0_changed:
            run_guarded(self.env, set_ia_p0_sql(self.year, self.p0_orig), self.spec.name)
            self.p0_changed = False
        for mod in reversed(self.reopened_mods):
            st, pay = self.send(CLOSE_ROUTE, {"module": mod, "action": "close", "fiscal_year": self.year, "period": self.month})
            if st != 200:
                errors.append(f"重结 {mod}: {_brief(st, pay)}")
        self.reopened_mods.clear()
        return errors


def _cleanup_close_and_ia(fix: _Fixture, errors: list[str]) -> None:
    for mod in reversed(fix.closed_mods):
        st, pay = fix.send(CLOSE_ROUTE, {"module": mod, "action": "reopen", "fiscal_year": fix.year, "period": fix.month})
        if st != 200:
            errors.append(f"取消结账 {mod}: {_brief(st, pay)}")
    fix.closed_mods.clear()
    state = fix.ia_state()
    if state[2] > 0:
        st, pay = fix.send(PERIOD_END_ROUTE, {"fiscal_year": fix.year, "period": fix.month, "action": "cancel"})
        if st != 200:
            errors.append(f"取消期末处理: {_brief(st, pay)}")
    if state[0] > 0:
        st, pay = fix.send(POST_ROUTE, {"fiscal_year": fix.year, "period": fix.month, "action": "unpost"})
        if st != 200:
            errors.append(f"恢复记账: {_brief(st, pay)}")


def _make_doc(fix: _Fixture, kind: str, doc_date: str, memo: str, lines: list[dict]) -> tuple[int, str]:
    rd = fix.out_rd if kind == "other_out" else fix.in_rd
    body = {"date": doc_date, "type": kind, "head": {"cWhCode": fix.wh, "cRdCode": rd, "dDate": doc_date, "cMemo": memo}, "lines": lines}
    status, payload = fix.send(_CREATE, body)
    if status != 200 or not payload.get("id"):
        return 0, f"新建 {kind} 应 200，实际 {_brief(status, payload)}"
    doc_id = int(payload["id"])
    status, vpay = fix.send(_VERIFY, {"date": doc_date, "type": kind, "id": doc_id, "action": "verify"})
    return (doc_id, "") if status == 200 else (doc_id, f"审核 {kind} {doc_id} 应 200，实际 {_brief(status, vpay)}")


def _pick_fixture(env: Env, spec: CaseSpec) -> tuple[_Fixture | None, str]:
    ym = _cells(env, spec, pick_closed_empty_month_sql(), 3)
    reopen_empty = ym is not None
    if ym is None:
        ym = _cells(env, spec, pick_open_month_sql(), 3)
    if ym is None:
        return None, "没有满足条件的存货核算月份"
    year, month, p0 = int(ym[0]), int(ym[1]), int(ym[2])
    picked = _cells(env, spec, pick_wh_items_sql(year, month), 7, allow_empty=4)
    if picked is None:
        return None, f"{year} 年 {month} 期没有满足条件的非货位仓库与存货"
    return _Fixture(env, spec, year, month, p0, *picked, reopen_empty=reopen_empty), ""


def _prepare_month(fix: _Fixture) -> tuple[str, str] | None:
    if not fix.reopen_empty:
        return None
    for mod in _REOPEN_FOR_CLOSE:
        st, pay = fix.send(CLOSE_ROUTE, {"module": mod, "action": "reopen", "fiscal_year": fix.year, "period": fix.month})
        if tier2_refused(st, pay):
            return "N/A", _NOT_TEST
        if st == 200:
            fix.reopened_mods.append(mod)
            continue
        if st == 409 and ("还没结账" in str(pay.get("message") or "") or "未启用" in str(pay.get("message") or "")):
            continue
        return "FAIL", f"准备空月取消 {mod} 结账失败：{_brief(st, pay)}"
    return None


def _check_period_end_dry_and_run(fix: _Fixture, base: dict) -> tuple[int, str]:
    st, pay = fix.send(PERIOD_END_ROUTE, dict(base, action="run", dry_run=True))
    detail = pay.get("detail") if isinstance(pay.get("detail"), dict) else {}
    if st != 200 or pay.get("dry_run") is not True or pay.get("mode") != "validate" or detail.get("engine") != "u8_rollup":
        return 0, "预演期末处理应 200 validate u8_rollup，实际 " + _brief(st, pay)
    if fix.ia_state()[2] != 0:
        return 0, "预演期末处理后 iPeriod=1 变了"
    st, pay = fix.send(PERIOD_END_ROUTE, dict(base, action="run"))
    if st != 200:
        return 0, "期末处理应 200，实际 " + _brief(st, pay)
    counts = pay.get("counts") if isinstance(pay.get("counts"), dict) else {}
    p1, uncosted = fix.ia_state()[2], _ints(fix.env, fix.spec, ia_extra_sql(fix.year, fix.month), 3)[2]
    if counts.get("engine") != "u8_rollup" or p1 <= 0 or uncosted != 0:
        return 0, f"期末处理回读异常：counts={counts}, p1={p1}, uncosted={uncosted}"
    return p1, ""


def _run_moving_with_uncosted(fix: _Fixture) -> tuple[str, str]:
    err = fix.make_vouchers(with_uncosted=True)
    if err or fix.uncosted_id <= 0:
        return "FAIL", err or "未挑到无成本存货用于测试 on_uncosted=skip"
    fix.ensure_p0()
    fix.set_style("移动平均法")
    base = {"fiscal_year": fix.year, "period": fix.month}
    st, pay = fix.send(PERIOD_END_ROUTE, dict(base, action="run"))
    if tier2_refused(st, pay):
        return "N/A", _NOT_TEST
    if st != 409 or "请先正常单据记账（ia/post）" not in str(pay.get("message") or "") or fix.ia_state()[0] != 0:
        return "FAIL", "未记账时 period_end 应 409（50043）且不写明细账，实际 " + _brief(st, pay)
    st, pay = fix.send(POST_ROUTE, dict(base, action="post"))
    if st != 409 or pay.get("code") != "state_mismatch" or "无法确定成本" not in str(pay.get("message") or ""):
        return "FAIL", "无成本存货缺省 refuse 应 409，实际 " + _brief(st, pay)
    err = _post_skip_and_verify(fix, base)
    if err:
        return "FAIL", err
    drop_errs: list[str] = []
    fix.drop_voucher("other_in", fix.uncosted_id, drop_errs)
    fix.uncosted_id = 0
    if drop_errs:
        return "FAIL", "删除无成本单据失败：" + "；".join(drop_errs)
    p1, err = _check_period_end_dry_and_run(fix, base)
    if err:
        return "FAIL", err
    return "PASS", f"{fix.year}-{fix.month:02d} 仓 {fix.wh}（移动平均法）skip 跳过无成本并记账 {fix.ia_state()[0]} 行、期末处理 {p1} 行"


def _post_skip_and_verify(fix: _Fixture, base: dict) -> str:
    st, pay = fix.send(POST_ROUTE, dict(base, action="post", on_uncosted="skip", dry_run=True))
    detail = pay.get("detail") if isinstance(pay.get("detail"), dict) else {}
    if st != 200 or pay.get("dry_run") is not True or pay.get("mode") != "validate" or detail.get("engine") != "u8_com":
        return "skip 预演记账应 200 validate u8_com，实际 " + _brief(st, pay)
    if fix.ia_state()[0] != 0 or fix.val_state()[1:] != (0, 0):
        return "预演记账后 IA_Subsidiary / IA_AutoAccountVouch / ca_tmpresult2 有残留"
    st, pay = fix.send(POST_ROUTE, dict(base, action="post", on_uncosted="skip"))
    if st != 200:
        return "skip 正式记账应 200，实际 " + _brief(st, pay)
    counts = pay.get("counts") if isinstance(pay.get("counts"), dict) else {}
    sub_after, (_, aav, tmp) = fix.ia_state()[0], fix.val_state()
    skipped_posted = _ints(fix.env, fix.spec, rd08_posted_sql(fix.uncosted_id), 1)[0]
    if counts.get("engine") != "u8_com" or sub_after < 4 or aav != 0 or tmp != 0 or skipped_posted != 0:
        return f"skip 记账回读异常：counts={counts}, sub={sub_after}, aav={aav}, tmp={tmp}, skipped={skipped_posted}"
    return ""


def _run_fifo(fix: _Fixture) -> tuple[str, str]:
    fix.clean_val_ass = True
    err = fix.make_vouchers()
    if err:
        return "FAIL", err
    fix.ensure_p0()
    fix.set_style("先进先出法")
    base = {"fiscal_year": fix.year, "period": fix.month}
    st, pay = fix.send(POST_ROUTE, dict(base, action="post", dry_run=True))
    if tier2_refused(st, pay):
        return "N/A", _NOT_TEST
    if st != 200 or pay.get("dry_run") is not True or pay.get("mode") != "validate":
        return "FAIL", "FIFO 预演记账应 200 validate，实际 " + _brief(st, pay)
    if fix.ia_state()[0] != 0 or fix.val_state() != (0, 0, 0):
        return "FAIL", f"FIFO 预演后有残留：ia={fix.ia_state()}, val={fix.val_state()}"
    st, pay = fix.send(POST_ROUTE, dict(base, action="post"))
    if st != 200:
        return "FAIL", "FIFO 正式记账应 200，实际 " + _brief(st, pay)
    va_cnt, aav_left, tmp_left = fix.val_state()
    sub_after = fix.ia_state()[0]
    if va_cnt <= 0 or sub_after < 4 or aav_left != 0 or tmp_left != 0:
        return "FAIL", f"FIFO 记账回读异常：sub={sub_after}, va={va_cnt}, aav={aav_left}, tmp={tmp_left}"
    p1, err = _check_period_end_dry_and_run(fix, base)
    if err:
        return "FAIL", err
    return "PASS", f"{fix.year}-{fix.month:02d} 仓 {fix.wh}（先进先出法）记账 {sub_after} 行、IA_ValuationAss {va_cnt} 行、期末处理 {p1} 行"


def _run_close_u8(fix: _Fixture) -> tuple[str, str]:
    err = fix.make_vouchers()
    if err:
        return "FAIL", err
    fix.ensure_p0()
    fix.set_style("移动平均法")
    base = {"fiscal_year": fix.year, "period": fix.month}
    st, pay = fix.send(POST_ROUTE, dict(base, action="post"))
    if tier2_refused(st, pay):
        return "N/A", _NOT_TEST
    if st != 200:
        return "FAIL", "结账前记账应 200，实际 " + _brief(st, pay)
    _, err = _check_period_end_dry_and_run(fix, base)
    if err:
        return "FAIL", err
    for mod in ("pu", "sa", "st"):
        st, pay = fix.send(CLOSE_ROUTE, {"module": mod, "action": "close", "fiscal_year": fix.year, "period": fix.month})
        if st == 200:
            fix.closed_mods.append(mod)
            continue
        if st == 409 and ("已结账" in str(pay.get("message") or "") or "未启用" in str(pay.get("message") or "")):
            continue
        return "FAIL", f"前置结账 {mod} 失败：{_brief(st, pay)}"
    return _assert_rpa_close(fix)


def _assert_rpa_close(fix: _Fixture) -> tuple[str, str]:
    base = {"module": "ia", "fiscal_year": fix.year, "period": fix.month}
    st, pay = fix.send(CLOSE_ROUTE, dict(base, action="close", dry_run=True))
    if st != 200 or pay.get("dry_run") is not True or pay.get("mode") != "validate" or fix.ia_state()[3] != 0:
        return "FAIL", "预演 IA 结账应 200 validate 且不改 bflag_IA，实际 " + _brief(st, pay)
    st, pay = fix.send(CLOSE_ROUTE, dict(base, action="close"))
    if st != 200 or pay.get("closed") is not True:
        return "FAIL", "IA 结账应 200 closed=true，实际 " + _brief(st, pay)
    fix.closed_mods.append("ia")
    counts = pay.get("ia_counts") if isinstance(pay.get("ia_counts"), dict) else {}
    close_snap = _ints(fix.env, fix.spec, ia_close_sql(fix.year, fix.month), 4)
    if counts.get("engine") != "u8_rpa" or fix.ia_state()[3] != 1 or close_snap[2] <= 0:
        return "FAIL", f"IA 结账回读异常：ia_counts={counts}, close_snap={close_snap}"
    st, rpay = fix.send(CLOSE_ROUTE, dict(base, action="reopen"))
    if st != 409 or rpay.get("code") != "state_mismatch" or _NO_COM not in str(rpay.get("message") or ""):
        return "FAIL", "非五项 IA 取消结账应 409 含准确文案，实际 " + _brief(st, rpay)
    return "PASS", f"{fix.year}-{fix.month:02d} 经 U8IARPASrv 结账成功（下月结转 {close_snap[2]} 行），非五项取消结账 409 拦截"


def _with_fixture(env: Env, spec: CaseSpec, fn) -> tuple[str, str]:
    try:
        fix, na = _pick_fixture(env, spec)
    except _ERRORS as exc:
        return "FAIL", str(exc)[:200]
    if fix is None:
        return "N/A", na
    try:
        verdict = _prepare_month(fix) or fn(fix)
    except _ERRORS as exc:
        verdict = ("FAIL", str(exc)[:200])
    try:
        clean_errs = fix.cleanup()
    except _ERRORS as exc:
        clean_errs = [str(exc)[:160]]
    if clean_errs:
        note = "清理失败：" + "；".join(clean_errs)
        return "FAIL", (verdict[1] + "；" + note if verdict[0] != "PASS" else note)[:240]
    return verdict


def ia_post_u8_moving(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    return _with_fixture(env, spec, _run_moving_with_uncosted)


def ia_post_u8_fifo(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    return _with_fixture(env, spec, _run_fifo)


def ia_close_u8_engine(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    return _with_fixture(env, spec, _run_close_u8)


def _expect_409_both(env: Env, year: int, month: int, needle: str, label: str) -> str:
    for route, action in ((POST_ROUTE, "post"), (PERIOD_END_ROUTE, "run")):
        st, pay = _send(env, route, {"fiscal_year": year, "period": month, "action": action})
        if st != 409 or pay.get("code") != "state_mismatch" or needle not in str(pay.get("message") or ""):
            return f"{label} {route} {action} 应 409 含「{needle}」，实际 {_brief(st, pay)}"
    return ""


def ia_undo_non5_refused(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    picked = _cells(env, spec, pick_any_wh_sql(), 4)
    if picked is None:
        return "N/A", "账套没有全月平均法仓库"
    wh, orig_style, orig_sale, orig_est = picked
    ym = _cells(env, spec, pick_open_month_sql(), 3)
    year, month = (int(ym[0]), int(ym[1])) if ym else (int(str(env.today)[:4]), int(str(env.today)[5:7]))
    run_guarded(env, set_wh_style_sql(wh, "移动平均法"), spec.name)
    try:
        for route, action in ((POST_ROUTE, "unpost"), (PERIOD_END_ROUTE, "cancel")):
            st, pay = _send(env, route, {"fiscal_year": year, "period": month, "action": action})
            if tier2_refused(st, pay):
                return "N/A", _NOT_TEST
            if st != 409 or pay.get("code") != "state_mismatch" or _NO_COM not in str(pay.get("message") or ""):
                return "FAIL", f"{route} {action} 应 409 含准确文案，实际 {_brief(st, pay)}"
        checks = (
            (set_sale_type_sql("销售发票"), "（该方式尚未实测）", "销售发票"),
            (set_sale_type_sql(orig_sale), "", ""),
            (set_value_style_sql("按存货核算"), "（该方式尚未实测）", "按存货核算"),
            (set_value_style_sql("按仓库核算"), "", ""),
            (set_estimate_sql("月初回冲"), "", ""),
            (set_wh_style_sql(wh, ""), "未设置计价方式", "空仓库计价方式"),
        )
        for sql, needle, label in checks:
            run_guarded(env, sql, spec.name)
            err = _expect_409_both(env, year, month, needle, label) if needle else ""
            if err:
                return "FAIL", err
        return "PASS", f"仓 {wh} 非五项反向 409 与销售发票/按存货核算/空计价方式前向 409 均拦截"
    finally:
        run_guarded(env, set_value_style_sql("按仓库核算"), spec.name)
        run_guarded(env, set_estimate_sql(orig_est), spec.name)
        run_guarded(env, set_sale_type_sql(orig_sale), spec.name)
        run_guarded(env, set_wh_style_sql(wh, orig_style), spec.name)


IA_U8_ENGINE_OPS = {
    "ia_post_u8_moving": ia_post_u8_moving,
    "ia_post_u8_fifo": ia_post_u8_fifo,
    "ia_close_u8_engine": ia_close_u8_engine,
    "ia_undo_non5_refused": ia_undo_non5_refused,
}


def ia_u8_engine_cases() -> list[CaseSpec]:
    tags = frozenset(("ia:post", "period:close"))
    specs = (
        ("ia-post-u8-engine-moving", "移动平均法：period_end 未记账 409、on_uncosted refuse/skip、ia/post 与 period_end 预演+正式并还原", "ia_post_u8_moving", (POST_ROUTE, PERIOD_END_ROUTE)),
        ("ia-post-u8-engine-fifo", "先进先出法：ia/post 写 IA_ValuationAss 与 ia/period_end 预演+正式并还原", "ia_post_u8_fifo", (POST_ROUTE, PERIOD_END_ROUTE)),
        ("ia-close-u8-engine", "移动平均法：记账、期末处理后经 U8IARPASrv 结账并断言非五项取消结账 409 后还原", "ia_close_u8_engine", (POST_ROUTE, PERIOD_END_ROUTE, CLOSE_ROUTE)),
        ("ia-undo-non5-refused", "非五项反向 409 与销售发票前向 409（尚未实测）", "ia_undo_non5_refused", (POST_ROUTE, PERIOD_END_ROUTE)),
    )
    return [CaseSpec(n, d, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=tags, routes=r, exclusive=True) for n, d, op, r in specs]
