"""有效权限路由：perm/snapshot（自己的权限，读权限）、perm/evaluate（别的操作员的权限，另有一级）。

两条都只转给桥（桥上是 SQL 读，用登录操作员的口令登录）。perm/evaluate 不是写路由：不走写入分类、写入策略和
只读账套，也不带 caller；权限由 co_access.PERM_EVALUATE 决定（信任项的 perm_evaluate），桥上再按
permEvaluateOperators 拦一次。perm/check_operations（写入操作的权限自检）访问级别同 perm/evaluate，但不带账套登录：
桥用自己的数据库连接读授权表，不登录 U8；桥上由 permCheckOperations 开关（缺省关闭，403 feature_disabled）。注册见 co_routes.POST_ROUTES。
"""

from __future__ import annotations

from typing import Any

from u8co_api.caller_rules import CallerScope
from u8co_api.co_clock import login_defaults
from u8co_api.co_compat_scope import granted_accounts
from u8co_api.co_models import CoAuth
from u8co_api.co_models_perm import (
    EVALUATE_HELP,
    EVALUATE_SUMMARY,
    SNAPSHOT_HELP,
    SNAPSHOT_SUMMARY,
    PermEvaluateIn,
    PermEvaluateOut,
    PermSnapshotOut,
)
from u8co_api.co_models_perm_ops import CHECK_HELP, CHECK_SUMMARY, PermCheckIn, PermCheckOut
from u8co_api.co_perm_ops import Ask, account_result, batches, plan_of
from u8co_api.co_service import (
    allow_acc,
    bridge_of,
    bridge_payload,
    call_bridge,
    ensure_co,
    read_unlogged,
    remember_co,
    remember_user,
)
from u8co_api.co_table import TAG_CO, CoRoute
from u8co_api.errors import ApiError

SNAPSHOT_ACTION = "co:perm/snapshot"
EVALUATE_ACTION = "co:perm/evaluate"
CHECK_ACTION = "co:perm/check_operations"


def run_perm_evaluate(request, caller, action: str, bridge_path: str, body: PermEvaluateIn) -> dict[str, Any]:
    """审计、权限（PERM_EVALUATE）、账套白名单，然后原样转给桥。"""
    remember_co(request, action, body)
    ensure_co(request, caller, action)
    allow_acc(request.app.state.settings, caller, body.acc)
    return call_bridge(request, body.acc, bridge_path, bridge_payload(body))


def run_perm_check(request, caller, action: str, bridge_path: str, body: PermCheckIn) -> dict[str, Any]:
    """只读例外按请求展开成检查范围，逐账套问服务它的桥（超过桥一次的上限时分批）；操作员是被查的人，不受信任项的登录操作员范围约束。"""
    del bridge_path
    settings = request.app.state.settings
    request.state.audit_action = action
    request.state.accs = list(body.accounts or ())
    remember_user(request)
    ensure_co(request, caller, action)
    for acc in body.accounts or ():
        allow_acc(settings, caller, acc)
    accounts = tuple(dict.fromkeys(body.accounts or sorted(granted_accounts(settings, caller))))
    ask = Ask(accounts, tuple(body.operators or ()), tuple(body.operations or ()))
    plan = plan_of(ask, settings.read_only_exceptions, _callers(request))
    year = body.year or int(login_defaults()[1])
    out: dict[str, Any] = {"ok": True, "year": year, "accounts": []}
    request.state.accs = list(plan.checks)
    for acc, users in plan.checks.items():
        replies = [_check_account(request, acc, {"year": year, "accounts": [acc], **part}) for part in batches(users)]
        out["accounts"].append(account_result(acc, replies, users))
    if plan.unscoped:
        out["unscoped"] = plan.unscoped
    request.state.outcome = "ok"
    return out


def _callers(request) -> tuple[CallerScope, ...]:
    """全部调用方的账套和操作员范围：信任项，加上当前可用的调用方密钥。"""
    keys = request.app.state.caller_keys
    trust = request.app.state.trust.entries()
    return trust if keys is None else (*trust, *keys.active())


def _check_account(request, acc: str, payload: dict[str, Any]) -> dict[str, Any]:
    bridge = bridge_of(request, acc)
    try:
        return read_unlogged(lambda: bridge.check_operations(payload), "操作员权限自检结果")
    except ApiError as exc:
        request.state.outcome = exc.code
        raise


PERM_ROUTES = (
    CoRoute(
        "/v1/co/perm/snapshot",
        "/v1/perm/snapshot",
        CoAuth,
        PermSnapshotOut,
        SNAPSHOT_SUMMARY,
        SNAPSHOT_HELP,
        "coPermSnapshot",
        SNAPSHOT_ACTION,
        TAG_CO,
    ),
    CoRoute(
        "/v1/co/perm/evaluate",
        "/v1/perm/evaluate",
        PermEvaluateIn,
        PermEvaluateOut,
        EVALUATE_SUMMARY,
        EVALUATE_HELP,
        "coPermEvaluate",
        EVALUATE_ACTION,
        TAG_CO,
        runner=run_perm_evaluate,
    ),
    CoRoute(
        "/v1/co/perm/check_operations",
        "/v1/perm/check_operations",
        PermCheckIn,
        PermCheckOut,
        CHECK_SUMMARY,
        CHECK_HELP,
        "coPermCheckOperations",
        CHECK_ACTION,
        TAG_CO,
        runner=run_perm_check,
    ),
)
