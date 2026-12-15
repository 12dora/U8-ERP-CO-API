"""模块级部门数据权限翻转用例（perm-module-dep，沿用 col-auth 模式）。

前提：桥权限缓存已关闭（permCacheSeconds=0）、配置了非主管测试操作员（account.perm_operator_file）、
该操作员既不是账套主管也不是部门数据权限管理员且没有部门授权行、账套有带部门的 sale_out / dispatch / sale_invoice。
步骤：
1. 打开 AA_BusObject_base department 记录级开关、保证全部已核对模块部门选项为 False →
   非管理员操作员 load sale_out / dispatch / sale_invoice 全部 200，snapshot 含 module_options（ST/SA department=False）；
   若基线可读 department 档案，此时 archives/get department 应为 403 no_permission（基础档案不受模块选项放宽）。
2. 把 ST bDepartmentCheck 设为 True →
   sale_out load 得 403 no_permission，dispatch 与 sale_invoice 仍 200，snapshot 的 ST.department=True 且指纹变化。
3. finally 分项恢复：逐条恢复改过的 AccInformation 选项（单条失败继续恢复其余项并汇总报错），再独立恢复
   AA_BusObject_base 开关并校验改动行数，任一项恢复失败均使整条用例 FAIL；恢复完成后确认 sale_out 恢复 200。
独占，仅挂在 ref 通道（901）。
"""

from __future__ import annotations

from co.e2e.casespec.col_auth import NO_PERM_OP, SNAP, perm_operator, restore_row, send
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import Fail, brief, row, rows, with_restore
from co.e2e.casespec.gate import stopped
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.perm_cache import NOT_OFF, is_off
from co.e2e.casespec.perm_module_dep_sql import (
    DEP_OPTIONS,
    dep_options_read_sql,
    dept_hold_sql,
    dept_switch_set_sql,
    dept_switch_sql,
    option_set_sql,
    pick_dept_sql,
    pick_doc_sql,
)

LOAD = "/v1/vouchers/load"
ARC_GET = "/v1/archives/get"
KINDS = ("sale_out", "dispatch", "sale_invoice")
_ST_DEP = ("ST", "bDepartmentCheck")


def _is_true(text: str) -> bool:
    return text.strip().lower() in ("1", "true")


class _Run:
    def __init__(self, env: Env, spec: CaseSpec) -> None:
        self.env = env
        self.spec = spec
        self.op = ""
        self.roles: list[str] = []
        self.switch_was = 0
        self.orig_opts: dict[tuple[str, str], str | None] = {}
        self.touched_opts: dict[tuple[str, str], str | None] = {}
        self.docs: dict[str, int] = {}
        self.dept_code = ""

    def not_ready(self) -> str:
        if not is_off(self.env):
            return NOT_OFF
        actor = perm_operator(self.env)
        if actor is None:
            return NO_PERM_OP
        self.op = actor.code.strip()
        reason = self._check_actor() or self._check_db() or self._pick_docs()
        if not reason:
            self._pick_dept()
        return reason

    def _check_actor(self) -> str:
        status, snap = send(self.env, SNAP, {})
        if status != 200:
            raise ValueError(f"perm/snapshot 得 {status} {snap.get('code')}")
        if snap.get("supervisor") is True:
            return "测试操作员是账套主管，记录级数据权限不生效"
        admins = {str(x).strip().lower() for x in (snap.get("data_admin") or [])}
        if "department" in admins:
            return "测试操作员是部门数据权限管理员"
        self.roles = [str(r).strip() for r in (snap.get("roles") or []) if str(r).strip()]
        return ""

    def _check_db(self) -> str:
        got = row(self.env, self.spec, dept_switch_sql())
        if len(got) != 2 or got[0] in ("", "0"):
            return "本账套没有 department 数据权限对象行"
        self.switch_was = 0 if got[1] in ("", "0") else 1
        held = row(self.env, self.spec, dept_hold_sql(self.op, self.roles))
        if held != ["0", "0"]:
            return f"测试操作员已有部门授权或管理员行（{held}），不适用无部门授权验证"
        for item in rows(self.env, self.spec, dep_options_read_sql()):
            if len(item) >= 4:
                self.orig_opts[(item[0].upper(), item[1])] = None if item[2] == "1" else item[3]
            elif len(item) >= 3:
                self.orig_opts[(item[0].upper(), item[1])] = item[2]
        if _ST_DEP not in self.orig_opts:
            return "本账套 AccInformation 缺少 ST bDepartmentCheck"
        return ""

    def _pick_docs(self) -> str:
        for kind in KINDS:
            picked = row(self.env, self.spec, pick_doc_sql(kind))
            if not picked or not picked[0].isdigit():
                return f"本账套没有带部门的 {kind} 单据"
            doc_id = int(picked[0])
            status, payload = send(self.env, LOAD, {"type": kind, "id": doc_id})
            if status != 200:
                return f"基线读取 {kind} {doc_id} 得 {status} {payload.get('code')}，测试操作员无权限或单据不可读"
            self.docs[kind] = doc_id
        return ""

    def _pick_dept(self) -> None:
        if self.switch_was != 0:
            return
        picked = row(self.env, self.spec, pick_dept_sql())
        if not picked or not picked[0]:
            return
        status, _payload = send(self.env, ARC_GET, {"archive": "department", "code": picked[0]})
        if status == 200:
            self.dept_code = picked[0]

    def set_option(self, mod: str, name: str, value: str) -> None:
        key = (mod, name)
        if key not in self.touched_opts and key in self.orig_opts:
            self.touched_opts[key] = self.orig_opts[key]
        got = row(self.env, self.spec, option_set_sql(mod, name, value))
        if not got or got[0] in ("", "0"):
            raise Fail(f"修改 {mod}.{name}={value} 未改到行")

    def ensure_switch_on(self) -> None:
        if self.switch_was != 0:
            return
        got = row(self.env, self.spec, dept_switch_set_sql(1))
        if not got or got[0] in ("", "0"):
            raise Fail("打开 department 数据权限开关未改到行")

    def _restore_one_option(self, mod: str, name: str, orig: str | None) -> str:
        shown = "NULL" if orig is None else orig
        try:
            got = restore_row(self.env, self.spec, option_set_sql(mod, name, orig), "已进入快照还原，模块选项留给还原")
        except Exception as exc:  # 单条选项恢复失败不能中断其余选项与账套开关的恢复
            return f"恢复 {mod}.{name}={shown} 出错：{type(exc).__name__} {exc}"
        if isinstance(got, str):
            return f"{mod}.{name}：{got}"
        if not got or got[0] in ("", "0"):
            return f"恢复 {mod}.{name}={shown} 未改到行"
        return ""

    def restore_options(self) -> str:
        problems: list[str] = []
        for (mod, name), orig in list(self.touched_opts.items()):
            note = self._restore_one_option(mod, name, orig)
            if note:
                problems.append(note)
        return "；".join(problems)

    def restore_switch(self) -> str:
        if self.switch_was != 0:
            return ""
        got = restore_row(self.env, self.spec, dept_switch_set_sql(0), "已进入快照还原，部门开关留给还原")
        if isinstance(got, str):
            return got
        if not got or got[0] in ("", "0"):
            return "恢复 department 数据权限开关未改到行"
        return ""

    def verify_restored(self) -> str:
        if stopped(self.env.ctx):
            return ""
        status, payload = send(self.env, LOAD, {"type": "sale_out", "id": self.docs["sale_out"]})
        if status != 200:
            return f"恢复后读取 sale_out {self.docs['sale_out']} 应 200，实际 " + brief(status, payload)
        if self.dept_code:
            arc_status, arc_payload = send(self.env, ARC_GET, {"archive": "department", "code": self.dept_code})
            if arc_status != 200:
                return f"恢复后读取部门档案 {self.dept_code} 应 200，实际 " + brief(arc_status, arc_payload)
        return ""


def _expect_status(run: _Run, kind: str, want: int, label: str) -> None:
    doc_id = run.docs[kind]
    status, payload = send(run.env, LOAD, {"type": kind, "id": doc_id})
    if status != want:
        raise Fail(f"{label}读取 {kind} {doc_id} 应 {want}，实际 " + brief(status, payload))
    if want == 403 and payload.get("code") != "no_permission":
        raise Fail(f"{label}读取 {kind} {doc_id} 应为 no_permission，实际 " + brief(status, payload))


def _expect_archive_denied(run: _Run) -> None:
    if not run.dept_code:
        return
    status, payload = send(run.env, ARC_GET, {"archive": "department", "code": run.dept_code})
    if status != 403 or payload.get("code") != "no_permission":
        raise Fail("department 开关开时 archives/get department 应 403 no_permission，实际 " + brief(status, payload))


def _snap(run: _Run, st_dep: bool) -> str:
    status, payload = send(run.env, SNAP, {})
    if status != 200:
        raise Fail("perm/snapshot 应 200，实际 " + brief(status, payload))
    mods = payload.get("module_options")
    if not isinstance(mods, dict):
        raise Fail("perm/snapshot 缺 module_options")
    if mods.get("ST", {}).get("department") is not st_dep or mods.get("SA", {}).get("department") is not False:
        raise Fail(f"module_options 不符：ST.dep={mods.get('ST', {}).get('department')} SA.dep={mods.get('SA', {}).get('department')}")
    return str(payload.get("fingerprint") or "")


def _execute(run: _Run) -> tuple[str, str]:
    run.ensure_switch_on()
    for mod, name in DEP_OPTIONS:
        orig = run.orig_opts.get((mod, name))
        if orig is not None and _is_true(orig):
            run.set_option(mod, name, "False")
    fp_off = _snap(run, False)
    for kind in KINDS:
        _expect_status(run, kind, 200, "部门选项全关时")
    _expect_archive_denied(run)
    run.set_option(_ST_DEP[0], _ST_DEP[1], "True")
    fp_on = _snap(run, True)
    if not fp_off or fp_off == fp_on:
        raise Fail("打开 ST bDepartmentCheck 后 snapshot fingerprint 未变化")
    _expect_status(run, "sale_out", 403, "ST bDepartmentCheck=True 时")
    _expect_status(run, "dispatch", 200, "ST bDepartmentCheck=True 时")
    _expect_status(run, "sale_invoice", 200, "ST bDepartmentCheck=True 时")
    arc = "，部门档案 403" if run.dept_code else ""
    return "PASS", f"department 开关开+选项全关时三类单据均 200{arc}；开 ST bDepartmentCheck 后 sale_out 403、dispatch/sale_invoice 仍 200、指纹变化，恢复正常"


def _log_restore_notes(env: Env, notes: list[str]) -> None:
    add_step = getattr(env.ctx, "add_step", None)
    if callable(add_step):
        add_step("perm-module-dep-restore", False, "；".join(notes))


def perm_module_dep(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    run = _Run(env, spec)
    reason = run.not_ready()
    if reason:
        return "N/A", reason
    undos = (
        ("恢复模块部门选项", run.restore_options),
        ("恢复 department 数据权限开关", run.restore_switch),
        ("确认恢复后读取正常", run.verify_restored),
    )
    return with_restore(lambda: _execute(run), undos, max_len=450, on_notes=lambda notes: _log_restore_notes(env, notes))


PERM_MODULE_DEP_OPS = {
    "perm_module_dep": perm_module_dep,
}


def perm_module_dep_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="perm_module_dep", id_from="none")
    return [
        CaseSpec(
            "perm-module-dep",
            "模块级部门数据权限：开关开+选项关时放行三类单据、拦部门档案，开 ST bDepartmentCheck 后仅拦 sale_out",
            (),
            (step,),
            True,
            optional=True,
            tags=frozenset(("perm",)),
            routes=(LOAD, SNAP, ARC_GET),
            exclusive=True,
        ),
    ]
