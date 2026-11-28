"""兼容性自检路由：compat/status（不登录，缺省桥）、compat/check（登录一次，立即检查）。注册见 co_routes.register_co_routes。"""

from __future__ import annotations

from typing import Any

from u8co_api.co_compat_scope import granted_accounts, narrow
from u8co_api.co_models_compat import (
    CHECK_HELP,
    CHECK_SUMMARY,
    STATUS_HELP,
    STATUS_SUMMARY,
    CompatCheckIn,
    CompatOut,
    CompatStatusIn,
)
from u8co_api.co_service import bridge_of, ensure_co, read_unlogged, remember_user, run_call
from u8co_api.co_table import TAG_CO, CoRoute
from u8co_api.errors import ApiError

STATUS_ACTION = "co:compat/status"


def run_compat_status(request, caller, action: str, bridge_path: str, body: CompatStatusIn) -> dict[str, Any]:
    """不带账套和口令，桥不登录 U8；总走缺省桥（分流桥各有自己的自检结果，健康检查里看摘要）。"""
    del bridge_path
    request.state.audit_action = "compat/status"
    remember_user(request)
    ensure_co(request, caller, action)
    bridge = bridge_of(request)
    try:
        result = read_unlogged(lambda: bridge.compat_status(body.detail), "兼容性自检状态")
    except ApiError as exc:
        request.state.outcome = exc.code
        raise
    request.state.outcome = "ok"
    return narrow(result, granted_accounts(request.app.state.settings, caller))


def run_compat_check(request, caller, action: str, bridge_path: str, body: CompatCheckIn) -> dict[str, Any]:
    """桥回的是服务器范围的结果；只留下检查的这个账套的库（和服务器范围的库），别的账套的库信息不出这个接口。"""
    return narrow(run_call(request, caller, action, bridge_path, body), frozenset({body.acc}))


COMPAT_ROUTES = (
    CoRoute(
        "/v1/co/compat/status",
        "/v1/compat/status",
        CompatStatusIn,
        CompatOut,
        STATUS_SUMMARY,
        STATUS_HELP,
        "coCompatStatus",
        STATUS_ACTION,
        TAG_CO,
        runner=run_compat_status,
        keep_null=True,
    ),
    CoRoute(
        "/v1/co/compat/check",
        "/v1/compat/check",
        CompatCheckIn,
        CompatOut,
        CHECK_SUMMARY,
        CHECK_HELP,
        "coCompatCheck",
        "co:compat/check",
        TAG_CO,
        runner=run_compat_check,
        keep_null=True,
    ),
)
