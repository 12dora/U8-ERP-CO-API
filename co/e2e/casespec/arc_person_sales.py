"""人员设置 / 取消业务员 `archive-person-salesperson`（archives/person_salesperson）：先用档案新增建一个测试人员（新增时即是业务员），
再 预演取消（不改库）→ 取消（带 expect，同键重放拿到同一结果）→ 再取消（changed:false）→ 设为业务员（带部门、有效日期）→ 再设（changed:false），
每一步用 SQL 核对 hr_hi_person.bPsnPerson 与 Person 行（取消时 Person 行被删，设为业务员时重建且部门对上）。

否定路径同用例：expect 不符 409 state_mismatch、不存在的部门 409 dept_invalid、人员不存在 404、salesperson 不是布尔值 400，且都不改库。
结束时删除自己建的人员。「取消已在总账辅助核算中使用的人员」只能在有这类数据的账套上人工核对（用例不去动真实人员，避免 U8 意外放行后无法还原）。
步骤 kind 为 core_personsales，挂在 arc_write.CORE_HANDLERS。
"""

from __future__ import annotations

from dataclasses import dataclass

from co.e2e.casespec.arc_cus_bodies import new_key
from co.e2e.casespec.arc_cus_person_bodies import expect, send, shown
from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.gl_voucher_bodies import ARC_SPECS, arc_data
from co.e2e.casespec.gl_voucher_sql import arc_count_sql, free_code_sql, safe_code
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.testdata import DataMissing
from co.e2e.testdata import value as td

_NAME = "archive-person-salesperson"
_OP = "person_salesperson"
_ROUTES = ("/v1/archives/person_salesperson", "/v1/archives/create", "/v1/archives/delete")
_MISSING = "ZZNOPER99"
_NO_DEPT = "ZZNODEPT"
_OK = (200, "")
_SEP = "|"


@dataclass
class _State:
    code: str = ""
    made: bool = False
    key: str = ""
    # 新建后 Person 行上的部门（取消再设回时用它核对）。
    dept: str = ""


def state_sql(code: str) -> str:
    """人员的业务员状态：`标志|Person 行数|Person 部门`（hr_hi_person 没有该人员时没有行）。"""
    safe = safe_code(code)
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(nvarchar(1), ISNULL(h.bPsnPerson, 0)) + N'{_SEP}'
  + CONVERT(nvarchar(4), (SELECT COUNT(*) FROM dbo.Person AS p WHERE p.cPersonCode = h.cPsn_Num)) + N'{_SEP}'
  + ISNULL((SELECT TOP (1) LTRIM(RTRIM(p.cDepCode)) FROM dbo.Person AS p WHERE p.cPersonCode = h.cPsn_Num), N'') AS v
FROM dbo.hr_hi_person AS h
WHERE h.cPsn_Num = N'{safe}';
"""


def _state(env: Env, spec: CaseSpec, code: str) -> tuple[str, str, str]:
    cell = first_cell(run_guarded(env, state_sql(code), spec.name)).strip()
    parts = cell.split(_SEP)
    if len(parts) != 3:
        raise RuntimeError(f"读不到人员 {code} 的业务员状态")
    return parts[0], parts[1], parts[2]


def _check_state(env: Env, spec: CaseSpec, code: str, want: tuple[str, str, str], label: str) -> str:
    """部门不分大小写比较（U8 编码不分大小写）。"""
    got = _state(env, spec, code)
    same = got[:2] == want[:2] and got[2].upper() == want[2].upper()
    return "" if same else f"{label}：库里状态 {got} 应为 {want}"


def _body(code: str, flag: object, **extra: object) -> dict:
    body: dict = {"code": code, "salesperson": flag}
    body.update(extra)
    return body


def _reply(payload: dict, code: str, flag: bool, changed: bool, dry: bool) -> str:
    head = (payload.get("ok"), payload.get("archive"), payload.get("code"), payload.get("salesperson"))
    if head != (True, "person", code, flag):
        return f"响应 {head} 与请求不符"
    if payload.get("changed") is not changed:
        return f"响应 changed={payload.get('changed')!r} 应为 {changed}"
    if dry and (payload.get("dry_run") is not True or payload.get("mode") != "validate"):
        return "预演响应应带 dry_run=true、mode=validate"
    return ""


def _post(env: Env, body: dict, want: tuple[int, str], label: str) -> tuple[str, dict]:
    status, payload = send(env, _OP, body)
    return expect(status, payload, want, label), payload


def _create(env: Env, state: _State) -> str:
    make = ARC_SPECS["person"][0]
    status, payload = send(env, "create", {"archive": "person", "code": state.code, "fields": make(state.code, env.today)})
    state.made = status == 200
    return expect(status, payload, _OK, "新建测试人员")


def _on_now(env: Env, spec: CaseSpec, state: _State) -> str:
    """新建的人员应是业务员（标志 1、Person 行在），记下 Person 行上的部门。"""
    flag, rows, dept = _state(env, spec, state.code)
    state.dept = dept
    return "" if (flag, rows) == ("1", "1") and dept else f"新建后：库里状态 {(flag, rows, dept)} 应是业务员且有部门"


def _dry_off(env: Env, spec: CaseSpec, state: _State) -> str:
    bad, payload = _post(env, _body(state.code, False, dry_run=True), _OK, "预演取消业务员")
    bad = bad or _reply(payload, state.code, False, True, True)
    return bad or _check_state(env, spec, state.code, ("1", "1", state.dept), "预演后")


def _off(env: Env, spec: CaseSpec, state: _State) -> str:
    body = _body(state.code, False, expect=True, idempotency_key=state.key)
    bad, payload = _post(env, body, _OK, "取消业务员")
    bad = bad or _reply(payload, state.code, False, True, False)
    bad = bad or _check_state(env, spec, state.code, ("0", "0", ""), "取消后")
    if bad:
        return bad
    again, replay = _post(env, body, _OK, "同键重放取消")
    if again or replay != payload:
        return again or "同键重放的响应应与第一次相同"
    return _check_state(env, spec, state.code, ("0", "0", ""), "重放后")


def _off_again(env: Env, spec: CaseSpec, state: _State) -> str:
    bad, payload = _post(env, _body(state.code, False), _OK, "重复取消")
    bad = bad or _reply(payload, state.code, False, False, False)
    return bad or _check_state(env, spec, state.code, ("0", "0", ""), "重复取消后")


def _refusals(env: Env, spec: CaseSpec, state: _State) -> str:
    """取消之后（状态 0|0|）：expect 不符、部门不存在、人员不存在、类型不对，库都不变。"""
    for body, want, label in (
        (_body(state.code, True, expect=True), (409, "state_mismatch"), "expect 不符"),
        (_body(state.code, True, dept=_NO_DEPT), (409, "dept_invalid"), "不存在的部门"),
        (_body(_MISSING, True), (404, "not_found"), "人员不存在"),
        (_body(state.code, "true"), (400, ""), "salesperson 不是布尔值"),
    ):
        bad, _payload = _post(env, body, want, label)
        if bad:
            return bad
    return _check_state(env, spec, state.code, ("0", "0", ""), "否定请求后")


def _on(env: Env, spec: CaseSpec, state: _State) -> str:
    dept = td("archives.person.dept")
    body = _body(state.code, True, dept=dept, valid_date=env.today[:10], expect=False)
    bad, payload = _post(env, body, _OK, "设为业务员")
    bad = bad or _reply(payload, state.code, True, True, False)
    bad = bad or _check_state(env, spec, state.code, ("1", "1", dept), "设为业务员后")
    if bad:
        return bad
    again, repeat = _post(env, _body(state.code, True), _OK, "重复设为业务员")
    return again or _reply(repeat, state.code, True, False, False) or _check_state(
        env, spec, state.code, ("1", "1", dept), "重复设置后"
    )


def _cycle(env: Env, spec: CaseSpec, state: _State) -> str:
    for step in (
        lambda: _create(env, state),
        lambda: _on_now(env, spec, state),
        lambda: _dry_off(env, spec, state),
        lambda: _off(env, spec, state),
        lambda: _off_again(env, spec, state),
        lambda: _refusals(env, spec, state),
        lambda: _on(env, spec, state),
    ):
        bad = step()
        if bad:
            return bad
    return ""


def _drop(env: Env, spec: CaseSpec, state: _State) -> str:
    """删除自己建的人员，并核对 hr_hi_person 里已没有。"""
    if not state.made:
        return ""
    status, payload = send(env, "delete", {"archive": "person", "code": state.code, "idempotency_key": new_key("personsales")})
    bad = expect(status, payload, _OK, "删除测试人员")
    if bad:
        return bad
    left = shown(first_cell(run_guarded(env, arc_count_sql("person", state.code), spec.name)))
    return "" if left == "0" else f"测试人员 {state.code} 没删掉"


def step_personsales(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    state = _State(key=new_key("personsales"))
    try:
        state.code = safe_code(first_cell(run_guarded(env, free_code_sql("person"), spec.name)).strip())
    except (RuntimeError, ValueError, DataMissing):
        return "SKIP", "账套里候选人员编码都被占用，或缺依赖档案"
    try:
        problem = _cycle(env, spec, state)
    except (RuntimeError, ValueError, DataMissing) as exc:
        problem = str(exc)[:200]
    try:
        undo = _drop(env, spec, state)
    except (RuntimeError, ValueError) as exc:
        undo = str(exc)[:200]
    if problem or undo:
        return "FAIL", "；".join(item for item in (undo, problem) if item)[:240]
    return "PASS", f"person {state.code} salesperson"


PERSONSALES_HANDLERS = {"core_personsales": step_personsales}


def personsales_cases() -> list[CaseSpec]:
    step = Step("core_personsales", id_from="none")
    title = "人员设置 / 取消业务员：取消删 Person 行、设为业务员重建并带部门，否定请求不改库"
    tags = frozenset({"arc:person", "arc:write"})
    return [CaseSpec(_NAME, title, (), (step,), True, data=arc_data("person"), tags=tags, routes=_ROUTES)]
