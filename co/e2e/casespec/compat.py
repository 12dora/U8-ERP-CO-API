"""U8 兼容性自检（compat/check），只读，任何通道都能跑。

compat：对本通道的测试账套调一次 compat/check（登录一次，操作员须是账套主管）。
  200 且 ok、summary、sections、databases、recorded 的形状对，并且没有不匹配或缺失的 COM 签名 → PASS；
  signatures 是 COM 签名自检，只有不匹配、缺失的行算差异（不看基线），所以它的 drift 就是桥和当前 U8 不匹配 → FAIL；
  其他范围（组件、程序集、EAI 文件、补丁、账套库）与基线不同只是告警，不影响结果，只记在说明里；
  桥回 404（旧版桥没有这条路由）→ N/A；其余 HTTP 错误 → FAIL。
说明里记 summary、各范围的状态、自动记录的条目数和差异总数（范围、账套库的 changes 之和），FAIL 另列出签名行；
用例是观察型（observe），PASS 时报告里保留这段说明。

步骤 kind 为 "custom"，sql_name 是操作名（COMPAT_OPS 并入 readonly.READ_OPS）。
"""

from __future__ import annotations

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.steps import auth_fields, invoke

ROUTE = "/v1/compat/check"
SIGNATURES = "signatures"
SUMMARIES = ("pending", "unknown", "drift", "no_baseline", "ok")


def _rows(payload: dict, key: str) -> list[dict] | None:
    rows = payload.get(key)
    if not isinstance(rows, list) or not all(isinstance(item, dict) for item in rows):
        return None
    return rows


def shape_problem(payload: dict) -> str:
    """形状：ok、summary、sections（每项有 name 和 status）、databases、recorded（旧版桥没有）。signatures 范围必须在。"""
    if payload.get("ok") is not True:
        return "响应缺 ok"
    if payload.get("summary") not in SUMMARIES:
        return f"summary 不认识：{payload.get('summary')}"
    sections = _rows(payload, "sections")
    if sections is None:
        return "sections 不是对象列表"
    for item in sections:
        if not isinstance(item.get("name"), str) or not isinstance(item.get("status"), str) or not item["status"]:
            return f"范围 {item.get('name')} 缺 status"
    if SIGNATURES not in [item["name"] for item in sections]:
        return "缺 signatures 范围"
    if _rows(payload, "databases") is None:
        return "databases 不是对象列表"
    recorded = payload.get("recorded")
    if recorded is not None and (type(recorded) is not int or recorded < 0):
        return f"recorded 不是条数：{recorded}"
    return ""


def _count(item: dict) -> int:
    value = item.get("changes")
    return value if type(value) is int and value > 0 else 0


def total_changes(payload: dict) -> int:
    """范围和账套库的 changes 之和（响应里的 changes 明细最多 200 条，不用它计数）。"""
    return sum(_count(item) for key in ("sections", "databases") for item in payload.get(key) or [])


def detail_of(payload: dict) -> str:
    states = "，".join(f"{item['name']} {item['status']}" for item in payload["sections"])
    recorded = payload.get("recorded")
    learned = "" if recorded is None else f"自动记录 {recorded} 条，"
    return f"summary {payload['summary']}（{states}），{learned}差异 {total_changes(payload)} 条"


def drifted(payload: dict) -> bool:
    return any(item["name"] == SIGNATURES and item["status"] == "drift" for item in payload["sections"])


def signature_rows(payload: dict) -> str:
    """差异明细里的签名行（键 现在的状态）；明细最多 200 条，签名排在账套库之后，可能列不到。"""
    rows = _rows(payload, "changes") or []
    return "；".join(f"{item.get('key')} {item.get('after')}" for item in rows if item.get("scope") == SIGNATURES)


def compat_check(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del spec, step
    status, payload = invoke(env.client, ROUTE, auth_fields(env))
    if status == 404:
        return "N/A", "桥没有 compat/check（旧版桥）"
    if status != 200:
        return "FAIL", f"compat/check 应 200，实际 {status} {payload.get('code')} {payload.get('message')}"[:240]
    problem = shape_problem(payload)
    if problem:
        return "FAIL", problem[:240]
    if drifted(payload):
        return "FAIL", ("COM 签名自检不通过：" + detail_of(payload) + "；" + signature_rows(payload))[:240]
    return "PASS", detail_of(payload)[:240]


COMPAT_OPS = {"compat_check": compat_check}


def compat_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="compat_check", id_from="none")
    return [
        CaseSpec(
            "compat",
            "U8 兼容性自检（compat/check：COM 签名不是 drift；其余范围的差异只记在说明里）",
            (),
            (step,),
            True,
            tags=frozenset(("compat",)),
            routes=(ROUTE,),
            observe=True,
        )
    ]
