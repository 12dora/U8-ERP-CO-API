"""写入前的功能权限检查（桥 config.json 的 writePermission）：受限操作员的写请求在进入处理函数之前按 U8 功能权限拒绝。

perm-write-gate：每个模块一项缺权限的预演 403（写明缺的功能号），账套操作员的同一请求越过检查（单据不存在 404）；组合写入同样拒绝。
主键取不存在的单据，全部带 dry_run，不写库。桥没有把 writePermission 配成 enforce、没配受限操作员或他持有相应权限时记 N/A。
"""

from __future__ import annotations

from co.e2e.cases import Operator
from co.e2e.casespec.col_auth import NO_PERM_OP, perm_operator
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.perm_check_io import call_as
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run

VERIFY = "/v1/vouchers/verify"
_COMPOSE = "/v1/transactions"
_SNAP = "/v1/perm/snapshot"
NOT_ENFORCED = "桥的 writePermission 不是 enforce"
_NO_DOC = 2147480000
# 单据类型 → 审核的功能号（各模块一种；生产订单的卡片、列表两个功能号任一即可）。
_NEEDS = {
    "sale_order": ("SA03010103",),
    "purchase_order": ("PU0303",),
    "other_in": ("ASM0503",),
    "ar_receipt": ("AR22103",),
    "ap_payment": ("AP22103",),
    "production_order": ("MO02001RLS", "MO03001RLS"),
}


def _verify(kind: str) -> dict:
    return {"type": kind, "id": _NO_DOC, "action": "verify"}


def _ask(env: Env, op: Operator, route: str, body: dict) -> tuple[int, str, str]:
    status, payload = call_as(env, op, route, {**body, "dry_run": True})
    return status, str(payload.get("code") or ""), str(payload.get("message") or "")


def refusal(status: int, code: str, message: str, needs: tuple[str, ...]) -> str:
    """应是写明全部功能号的 403；不是时返回原因。"""
    if (status, code) == (403, "no_permission") and all(f"（{need}）" in message for need in needs):
        return ""
    return f"应 403 no_permission 并写明 {'、'.join(needs)}，实际 {status} {code} {message}"[:240]


def enforced(env: Env, op: Operator) -> bool:
    """桥是否会在处理函数之前拒绝这个操作员（他没有销售订单审核权限时才看得出）。"""
    return not refusal(*_ask(env, op, VERIFY, _verify("sale_order")), _NEEDS["sale_order"])


def _actor(run: _Run) -> tuple[Operator, dict[str, tuple[str, ...]]]:
    op = perm_operator(run.env)
    if op is None:
        raise _NotApplicable(NO_PERM_OP)
    status, snap = call_as(run.env, op, _SNAP, {})
    if status != 200:
        raise _Fail(f"受限操作员 perm/snapshot 得 {status} {snap.get('code')}")
    held = set(snap.get("functions") or [])
    if snap.get("supervisor") is True or held & set(_NEEDS["sale_order"]):
        raise _NotApplicable("受限操作员是账套主管或已有销售订单审核权限")
    if not enforced(run.env, op):
        raise _NotApplicable(NOT_ENFORCED)
    return op, {kind: needs for kind, needs in _NEEDS.items() if not held & set(needs)}


def _gate_body(run: _Run) -> tuple[str, str]:
    op, needs = _actor(run)
    for kind, codes in needs.items():
        problem = refusal(*_ask(run.env, op, VERIFY, _verify(kind)), codes)
        if problem:
            raise _Fail(f"{kind} 审核：{problem}")
    steps = [{"path": "vouchers/verify", "body": _verify("sale_order")}]
    problem = refusal(*_ask(run.env, op, _COMPOSE, {"steps": steps}), _NEEDS["sale_order"])
    if problem:
        raise _Fail(f"组合写入：{problem}")
    status, payload = run.send(VERIFY, {**_verify("sale_order"), "dry_run": True})
    if status != 404:
        raise _Fail(f"账套操作员应越过检查得 404，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])
    return "PASS", f"缺功能权限的审核 403：{'、'.join(needs)}；组合写入 403；账套操作员越过检查"


PERM_WRITE_GATE_OPS = {"perm_write_gate": lambda env, spec, _step: _guard(env, spec, _gate_body)}


def perm_write_gate_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="perm_write_gate", id_from="none")
    return [CaseSpec("perm-write-gate", "受限操作员缺功能权限时，各模块的写请求在执行前 403",
                     (), (step,), True, optional=True, tags=frozenset(("perm",)), routes=(VERIFY, _COMPOSE, _SNAP))]
