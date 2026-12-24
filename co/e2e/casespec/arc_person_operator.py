"""人员对应操作员 `archive-person-operator`（archives/person_operator）：测试账套上挑两个没有对应的在职人员和一个没有对应的操作员
（操作员取自 archives/list operator，state 为 0、person_code 为空、不是登录操作员），
预演建立（rollback，库不变）→ 建立（同键重放拿到同一结果）→ 读操作员档案看到 person_code → 否定请求 → 解除 → 再解除，
每一步用 SQL 核对 UserHrPersonContro 的行数。

否定路径同用例：已对应的再建立 409、操作员已被别的人员占用 409、操作员不存在 404、人员不存在 404、action 不对 400、
解除时对不上 409，且都不改库。结束时若这一对还在就解除（还原）。步骤 kind 为 core_personoperator，挂在 arc_write.CORE_HANDLERS。
"""

from __future__ import annotations

from dataclasses import dataclass

from co.e2e.casespec.arc_cus_bodies import new_key
from co.e2e.casespec.arc_cus_person_bodies import expect, send
from co.e2e.casespec.arc_person_operator_sql import free_persons_sql, link_count_sql, safe_person
from co.e2e.casespec.arc_probe_sql import safe_user
from co.e2e.casespec.assertutil import first_cell, sql_cells
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e import testdata

_NAME = "archive-person-operator"
_OP = "person_operator"
_ROUTES = ("/v1/archives/person_operator", "/v1/archives/list", "/v1/archives/get")
_MISSING_PERSON = "ZZNOPER99"
_MISSING_USER = "ZZNOUSR99"
_OK = (200, "")
_PAGE = 100


@dataclass
class _State:
    person: str = ""
    other: str = ""
    user: str = ""
    key: str = ""
    # 回滚、清理用：本用例是否已经建立过对应。
    linked: bool = False


def _counts(env: Env, spec: CaseSpec, state: _State, person: str | None = None) -> tuple[str, str, str]:
    cell = first_cell(run_guarded(env, link_count_sql(person or state.person, state.user), spec.name)).strip()
    parts = cell.split("|")
    if len(parts) != 3:
        raise RuntimeError("读不到对应行数")
    return parts[0], parts[1], parts[2]


def _check(env: Env, spec: CaseSpec, state: _State, want: tuple[str, str, str], label: str) -> str:
    got = _counts(env, spec, state)
    return "" if got == want else f"{label}：库里行数 {got} 应为 {want}"


def _body(state: _State, action: str, **extra: object) -> dict:
    body: dict = {"person": state.person, "user": state.user, "action": action}
    body.update(extra)
    return body


def _post(env: Env, body: dict, want: tuple[int, str], label: str) -> tuple[str, dict]:
    status, payload = send(env, _OP, body)
    return expect(status, payload, want, label), payload


def _reply(payload: dict, state: _State, linked: bool) -> str:
    head = (payload.get("ok"), payload.get("person"), payload.get("linked"))
    want = (True, state.person, linked)
    if head[0] is not True or str(head[1]).upper() != want[1].upper() or head[2] is not linked:
        return f"响应 {head} 与请求 {want} 不符"
    if str(payload.get("user") or "").upper() != state.user.upper():
        return f"响应 user={payload.get('user')!r} 与请求 {state.user!r} 不符"
    return ""


def _free_persons() -> str:
    # 测试数据配了在职状态编码就用它，和造数、人员档案用例一致。
    if testdata.first_missing(("archives.person.employ_state",)):
        return free_persons_sql()
    return free_persons_sql(testdata.value("archives.person.employ_state"))


def _pick(env: Env, spec: CaseSpec, state: _State) -> str:
    """挑两个自由人员和一个自由操作员；挑不到返回 SKIP 说明。"""
    persons = [safe_person(item) for item in sql_cells(run_guarded(env, _free_persons(), spec.name))]
    if len(persons) < 2:
        return "SKIP:账套里没有两个在职且没有对应操作员的人员"
    state.person, state.other = persons
    status, payload = send(env, "list", {"archive": "operator", "limit": _PAGE})
    if status != 200:
        raise RuntimeError(f"操作员列表 {status} {payload.get('code')}")
    me = env.operator.code.upper()
    for row in payload.get("items") or []:
        code = str(row.get("code") or "")
        if row.get("state") == 0 and not row.get("person_code") and code.upper() != me:
            try:
                state.user = safe_user(code)
            except ValueError:
                continue
            return ""
    return "SKIP:前 100 个操作员里没有 state 为 0 且没有对应人员的"


def _operator_person(env: Env, state: _State) -> str:
    status, payload = send(env, "get", {"archive": "operator", "code": state.user})
    if status != 200:
        return f"读操作员档案 {status} {payload.get('code')}"
    fields = payload.get("fields") if isinstance(payload.get("fields"), dict) else {}
    return str(fields.get("person_code") or "")


def _dry(env: Env, spec: CaseSpec, state: _State) -> str:
    bad, payload = _post(env, _body(state, "link", dry_run=True), _OK, "预演建立")
    if bad:
        return bad
    if payload.get("dry_run") is not True or payload.get("mode") != "rollback":
        return "预演响应应带 dry_run=true、mode=rollback"
    return _check(env, spec, state, ("0", "0", "0"), "预演后")


def _link(env: Env, spec: CaseSpec, state: _State) -> str:
    body = _body(state, "link", idempotency_key=state.key)
    bad, payload = _post(env, body, _OK, "建立对应")
    state.linked = state.linked or not bad
    bad = bad or _reply(payload, state, True) or _check(env, spec, state, ("1", "1", "1"), "建立后")
    if bad:
        return bad
    again, replay = _post(env, body, _OK, "同键重放建立")
    if again or replay != payload:
        return again or "同键重放的响应应与第一次相同"
    seen = _operator_person(env, state)
    if seen.upper() != state.person.upper():
        return f"建立后操作员档案 person_code={seen!r} 应为 {state.person!r}"
    return _check(env, spec, state, ("1", "1", "1"), "重放后")


def _refusals(env: Env, spec: CaseSpec, state: _State) -> str:
    """已对应时：重复建立、操作员被别的人员占用、不存在的操作员或人员、action 不对、解除对不上，库都不变。"""
    other = _State(person=state.other, user=state.user)
    for body, want, label in (
        (_body(state, "link"), (409, "state_mismatch"), "已对应的再建立"),
        (_body(other, "link"), (409, "state_mismatch"), "操作员已被别的人员占用"),
        ({"person": state.other, "user": _MISSING_USER, "action": "link"}, (404, "not_found"), "操作员不存在"),
        ({"person": _MISSING_PERSON, "user": state.user, "action": "link"}, (404, "not_found"), "人员不存在"),
        (_body(state, "replace"), (400, ""), "action 不对"),
        ({"person": state.other, "user": state.user, "action": "unlink"}, (409, "state_mismatch"), "解除别人的对应"),
        ({"person": state.person, "user": _MISSING_USER, "action": "unlink"}, (409, "state_mismatch"), "解除对不上"),
    ):
        bad, _payload = _post(env, body, want, label)
        if bad:
            return bad
    other_counts = _counts(env, spec, state, state.other)
    if other_counts[0] != "0" or other_counts[1] != "0":
        return f"否定请求后另一个人员出现了对应：{other_counts}"
    return _check(env, spec, state, ("1", "1", "1"), "否定请求后")


def _unlink(env: Env, spec: CaseSpec, state: _State) -> str:
    bad, payload = _post(env, _body(state, "unlink"), _OK, "解除对应")
    bad = bad or _reply(payload, state, False) or _check(env, spec, state, ("0", "0", "0"), "解除后")
    if bad:
        return bad
    state.linked = False
    seen = _operator_person(env, state)
    if seen:
        return f"解除后操作员档案 person_code={seen!r} 应为空"
    again, _payload = _post(env, _body(state, "unlink"), (409, "state_mismatch"), "再解除")
    return again or _check(env, spec, state, ("0", "0", "0"), "再解除后")


def _undo(env: Env, spec: CaseSpec, state: _State) -> str:
    """还原：这一对还在就解除。"""
    if not state.linked or not state.person:
        return ""
    status, payload = send(env, _OP, _body(state, "unlink"))
    bad = expect(status, payload, _OK, "还原：解除对应")
    return bad or _check(env, spec, state, ("0", "0", "0"), "还原后")


def step_personoperator(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    state = _State(key=new_key("personoperator"))
    try:
        skip = _pick(env, spec, state)
    except (RuntimeError, ValueError) as exc:
        return "FAIL", str(exc)[:200]
    if skip:
        return "SKIP", skip[5:]
    problem = _run(env, spec, state)
    try:
        undo = _undo(env, spec, state)
    except (RuntimeError, ValueError) as exc:
        undo = str(exc)[:200]
    if problem or undo:
        return "FAIL", "；".join(item for item in (undo, problem) if item)[:240]
    return "PASS", f"person {state.person} <-> user {state.user} link/unlink"


def _run(env: Env, spec: CaseSpec, state: _State) -> str:
    try:
        for step in (_dry, _link, _refusals, _unlink):
            bad = step(env, spec, state)
            if bad:
                return bad
    except (RuntimeError, ValueError) as exc:
        return str(exc)[:200]
    return ""


PERSONOPERATOR_HANDLERS = {"core_personoperator": step_personoperator}


def personoperator_cases() -> list[CaseSpec]:
    step = Step("core_personoperator", id_from="none")
    title = "人员对应操作员：预演回滚、建立后操作员档案带人员、否定请求不改库、解除还原"
    tags = frozenset({"arc:person", "arc:operator", "arc:write"})
    return [CaseSpec(_NAME, title, (), (step,), True, data=(), tags=tags, routes=_ROUTES)]
