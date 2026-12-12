"""幂等台账（idempotency/status）的用例。每个键都是新的随机键（每次运行不同）。

idempotency-status-executed：带键真建一张销售订单 → status 按键查到 executed、atomic、doc_id 是新单主键、单据还在
  → 删除新单。中途失败时按记下的主键尽力删除（MB_CLEANUP）。
idempotency-status-fenced：新键先查 status → not_executed（同时封存）→ 再查一次仍是 not_executed
  → 用这个键新建销售订单 409 key_fenced（执行前拒绝，不会建单）→ 再查仍是 not_executed。
idempotency-status-dry：新建的预演（dry_run）带键 → 登录前 400 field=idempotency_key（预演不占键）→ status not_executed（封存）。
"""

from __future__ import annotations

from co.e2e.casespec.assertutil import status_problem
from co.e2e.casespec.bodies import sale_body
from co.e2e.casespec.dry_ops import send
from co.e2e.casespec.env import Env
from co.e2e.casespec.idem_routes import expect, new_key
from co.e2e.casespec.model import CaseSpec, Step

IDEM_STATUS = "/v1/idempotency/status"
CREATE, DELETE = "/v1/vouchers/create", "/v1/vouchers/delete"
ST_SO_KEY = "is_so"


def status_of(env: Env, key: str, route: str = CREATE) -> tuple[str, dict]:
    """idempotency/status：返回（问题, 正文）。route 必填，是原请求的写路由（这里都是新建）。"""
    body = {"idempotency_key": key, "route": "/u8co" + route}
    status, payload = send(env, IDEM_STATUS, body)
    bad = status_problem(status, payload, 200, "")
    return (f"idempotency/status {bad}"[:200] if bad else ""), payload


def expect_state(env: Env, key: str, state: str) -> str:
    problem, payload = status_of(env, key)
    if problem:
        return problem
    if payload.get("state") != state:
        return f"idempotency/status state={payload.get('state')} reason={payload.get('reason')}，期望 {state}"
    if state == "not_executed" and payload.get("fenced") is not True:
        return "idempotency/status not_executed 但没有 fenced=true"
    return ""


def executed(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    key = new_key()
    status, made = send(env, CREATE, dict(sale_body(env), idempotency_key=key))
    bad = status_problem(status, made, 200, "")
    if bad:
        return "FAIL", f"带键新建 {bad}"[:240]
    env.bag[ST_SO_KEY] = str(made.get("id", ""))
    problem, payload = status_of(env, key, CREATE)
    if not problem and payload.get("state") != "executed":
        problem = f"state={payload.get('state')} reason={payload.get('reason')}"
    if not problem and str(payload.get("doc_id")) != str(made.get("id")):
        problem = f"doc_id={payload.get('doc_id')}，新单主键 {made.get('id')}"
    if not problem and (payload.get("atomic") is not True or payload.get("doc_exists") is not True):
        problem = f"atomic={payload.get('atomic')} doc_exists={payload.get('doc_exists')}"
    if not problem and (payload.get("doc_kind") != "sale_order" or payload.get("source") != "ledger"):
        problem = f"doc_kind={payload.get('doc_kind')} source={payload.get('source')}"
    if not problem and str((payload.get("response") or {}).get("id")) != str(made.get("id")):
        problem = "没有带回当时的成功响应（文件记录应仍保留）"
    return ("FAIL", problem[:240]) if problem else ("PASS", f"executed doc_id={payload.get('doc_id')}")


def drop(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    raw = env.bag.get(ST_SO_KEY, "")
    if not raw.isdigit():
        return "FAIL", "没有新建的销售订单"
    problem = expect(env, DELETE, {"type": "sale_order", "id": int(raw)}, 200, "")
    if not problem:
        env.bag.pop(ST_SO_KEY, None)
    return ("FAIL", problem) if problem else ("PASS", "已删除")


def fenced(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    key = new_key()
    problem = expect_state(env, key, "not_executed") or expect_state(env, key, "not_executed")
    # 封存之后带这个键的写请求在执行前 409，不会建单。
    problem = problem or expect(env, CREATE, dict(sale_body(env), idempotency_key=key), 409, "key_fenced")
    problem = problem or expect_state(env, key, "not_executed")
    return ("FAIL", problem[:240]) if problem else ("PASS", "not_executed 封存，之后带键新建 409 key_fenced")


def dry(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    key = new_key()
    status, payload = send(env, CREATE, dict(sale_body(env), idempotency_key=key, dry_run=True))
    problem = status_problem(status, payload, 400, "")
    if not problem and payload.get("field") != "idempotency_key":
        problem = f"field={payload.get('field')}"
    problem = problem or expect_state(env, key, "not_executed")
    return ("FAIL", problem[:240]) if problem else ("PASS", "预演带键 400，status not_executed")


IS_OPS = {"is_executed": executed, "is_drop": drop, "is_fenced": fenced, "is_dry": dry}


def _custom(route: str, op: str) -> Step:
    return Step("custom", route, sql_name=op, id_from="none")


def idem_status_cases() -> list[CaseSpec]:
    done = CaseSpec(
        "idempotency-status-executed",
        "幂等台账：带键新建销售订单后 idempotency/status 答 executed（原子、单据主键、单据还在），再删除",
        ("sale_master",),
        (_custom(CREATE, "is_executed"), _custom(DELETE, "is_drop")),
        True,
        tags=frozenset(("w:sale_order",)),
        routes=(CREATE, DELETE, IDEM_STATUS),
    )
    fence = CaseSpec(
        "idempotency-status-fenced",
        "幂等台账：新键 status 答 not_executed 并封存，之后带这个键新建 409 key_fenced、不建单",
        ("sale_master",),
        (_custom(IDEM_STATUS, "is_fenced"),),
        True,
        routes=(CREATE, IDEM_STATUS),
    )
    dry_case = CaseSpec(
        "idempotency-status-dry",
        "幂等台账：预演带键登录前 400（不占键），status 答 not_executed",
        ("sale_master",),
        (_custom(IDEM_STATUS, "is_dry"),),
        True,
        routes=(CREATE, IDEM_STATUS),
    )
    return [done, fence, dry_case]


def cleanup(env: Env, _case: str) -> str:
    raw = env.bag.get(ST_SO_KEY, "")
    if not raw.isdigit():
        return "没有新建的销售订单"
    try:
        return "删除 " + str(send(env, DELETE, {"type": "sale_order", "id": int(raw)})[0])
    except (OSError, RuntimeError, ValueError) as exc:
        return "删除出错 " + str(exc)[:60]


IS_CLEANUP = {"idempotency-status-executed": cleanup}
