"""测试账套维护路由（维护类权限 account_ops）：copy、refresh、delete、adopt、list、jobs/{id}。

不传 U8 操作员口令，不走业务账套白名单 U8CO_ACCOUNTS 与写入策略；所有结构性保护由桥在执行前核验。
权限只认信任项的 account_ops: true 且令牌有读或写权限，读、写、经营管理、调用统计权限均不能代替。
"""

from __future__ import annotations

from collections.abc import Callable
from typing import Any

from fastapi import APIRouter, Depends, Query, Request

from u8co_api.auth import Caller
from u8co_api.co_access import access_note, access_of
from u8co_api.co_idem import caller_tag
from u8co_api.co_models_accounts import (
    ADOPT_HELP,
    ADOPT_SUMMARY,
    CLEANUP_HELP,
    CLEANUP_SUMMARY,
    COPY_HELP,
    COPY_SUMMARY,
    DELETE_HELP,
    DELETE_SUMMARY,
    JOB_HELP,
    JOB_ID_RE,
    JOB_SUMMARY,
    LIST_HELP,
    LIST_SUMMARY,
    REFRESH_HELP,
    REFRESH_SUMMARY,
    AccountAdoptIn,
    AccountAdoptOut,
    AccountCleanupIn,
    AccountCopyIn,
    AccountDeleteIn,
    AccountJobOut,
    AccountListOut,
    AccountOpOut,
    AccountRefreshIn,
)
from u8co_api.co_service import bridge_of, ensure_co, is_read_only_account, read_unlogged, remember_user
from u8co_api.co_table import TAG_CO, CoRoute
from u8co_api.deps import current_caller as _caller
from u8co_api.errors import ApiError, bad_request, forbidden

LIST_ACTION = "co:accounts/list"
JOB_ACTION = "co:accounts/jobs/{id}"
ACCOUNT_DRY_RUN_ACTIONS = frozenset(
    ("co:accounts/copy", "co:accounts/refresh", "co:accounts/delete", "co:accounts/cleanup")
)
ACCOUNT_DRY_RUN_QUERY = Query(
    False,
    description="true 时同步执行全部前置检查与 UFSystem 事务并回滚，返回执行计划（不实际备份、还原或删库）。",
)


def account_dry_run_dep(request: Request, dry_run: bool = ACCOUNT_DRY_RUN_QUERY) -> bool:
    """路由级依赖：声明查询参数 dry_run 并写入 request.state，避免端点超过 5 个形参。"""
    request.state.account_dry_run = dry_run
    return dry_run


def _check_not_readonly_target(request: Request, target: str | None) -> None:
    """API 侧防误伤只读账套：U8CO_READONLY_ACCOUNTS 禁止作为维护目标；其余生产/测试账套范围由桥统一核验。"""
    if not isinstance(target, str) or not target:
        return
    if is_read_only_account(request.app.state.settings, target):
        raise forbidden("只读账套（U8CO_READONLY_ACCOUNTS）禁止作为账套维护目标", "account_protected")


def run_account_post(request, caller: Caller, action: str, bridge_path: str, body) -> dict[str, Any]:
    """账套维护 POST 路由执行器（copy / refresh / delete / cleanup / adopt），发往缺省桥（不传口令）。"""
    request.state.audit_action = action
    target = getattr(body, "target", None)
    request.state.accs = [target] if isinstance(target, str) and target else []
    dry_run = getattr(request.state, "account_dry_run", False) is True
    request.state.dry_run = dry_run
    remember_user(request)
    ensure_co(request, caller, action)
    _check_not_readonly_target(request, target)
    payload = body.model_dump(exclude_none=True)
    if dry_run:
        payload["dry_run"] = True
    payload["caller"] = caller_tag(caller)
    bridge = bridge_of(request)
    try:
        if dry_run:
            result = read_unlogged(lambda: bridge.account_post(bridge_path, payload), "账套维护预演")
        else:
            result = bridge.account_post(bridge_path, payload)
    except ApiError as exc:
        request.state.outcome = exc.code
        raise
    if not request.state.accs and isinstance(result.get("target"), str):
        request.state.accs = [result["target"]]
    request.state.outcome = "ok"
    return result


def co_accounts_list(request: Request, caller: Caller = Depends(_caller)) -> dict[str, Any]:
    request.state.audit_action = LIST_ACTION
    remember_user(request)
    ensure_co(request, caller, LIST_ACTION)
    bridge = bridge_of(request)
    try:
        result = read_unlogged(lambda: bridge.account_get("/v1/accounts/list"), "测试账套列表")
    except ApiError as exc:
        request.state.outcome = exc.code
        raise
    request.state.outcome = "ok"
    return result


def co_accounts_job(id: str, request: Request, caller: Caller = Depends(_caller)) -> dict[str, Any]:
    request.state.audit_action = JOB_ACTION
    remember_user(request)
    ensure_co(request, caller, JOB_ACTION)
    if JOB_ID_RE.fullmatch(id) is None:
        raise bad_request("任务标识格式无效", field="id")
    bridge = bridge_of(request)
    try:
        result = read_unlogged(lambda: bridge.account_get(f"/v1/accounts/jobs/{id}"), "账套维护任务状态")
    except ApiError as exc:
        request.state.outcome = exc.code
        raise
    request.state.outcome = "ok"
    return result


ACCOUNT_POST_ROUTES = (
    CoRoute(
        "/v1/co/accounts/copy",
        "/v1/accounts/copy",
        AccountCopyIn,
        AccountOpOut,
        COPY_SUMMARY,
        COPY_HELP,
        "coAccountsCopy",
        "co:accounts/copy",
        TAG_CO,
        runner=run_account_post,
    ),
    CoRoute(
        "/v1/co/accounts/refresh",
        "/v1/accounts/refresh",
        AccountRefreshIn,
        AccountOpOut,
        REFRESH_SUMMARY,
        REFRESH_HELP,
        "coAccountsRefresh",
        "co:accounts/refresh",
        TAG_CO,
        runner=run_account_post,
    ),
    CoRoute(
        "/v1/co/accounts/delete",
        "/v1/accounts/delete",
        AccountDeleteIn,
        AccountOpOut,
        DELETE_SUMMARY,
        DELETE_HELP,
        "coAccountsDelete",
        "co:accounts/delete",
        TAG_CO,
        runner=run_account_post,
    ),
    CoRoute(
        "/v1/co/accounts/cleanup",
        "/v1/accounts/cleanup",
        AccountCleanupIn,
        AccountOpOut,
        CLEANUP_SUMMARY,
        CLEANUP_HELP,
        "coAccountsCleanup",
        "co:accounts/cleanup",
        TAG_CO,
        runner=run_account_post,
    ),
    CoRoute(
        "/v1/co/accounts/adopt",
        "/v1/accounts/adopt",
        AccountAdoptIn,
        AccountAdoptOut,
        ADOPT_SUMMARY,
        ADOPT_HELP,
        "coAccountsAdopt",
        "co:accounts/adopt",
        TAG_CO,
        runner=run_account_post,
    ),
)


def register_account_gets(router: APIRouter, errors: dict, slot_for: Callable[[str], Callable]) -> None:
    router.add_api_route(
        "/v1/co/accounts/list",
        co_accounts_list,
        methods=["GET"],
        response_model=AccountListOut,
        responses=errors,
        summary=LIST_SUMMARY,
        description=LIST_HELP + "\n\n" + access_note(LIST_ACTION),
        tags=[TAG_CO],
        operation_id="coAccountsList",
        response_model_exclude_none=True,
        dependencies=[Depends(slot_for(LIST_ACTION))],
        openapi_extra={"x-u8co-access": access_of(LIST_ACTION)},
    )
    router.add_api_route(
        "/v1/co/accounts/jobs/{id}",
        co_accounts_job,
        methods=["GET"],
        response_model=AccountJobOut,
        responses=errors,
        summary=JOB_SUMMARY,
        description=JOB_HELP + "\n\n" + access_note(JOB_ACTION),
        tags=[TAG_CO],
        operation_id="coAccountsJob",
        response_model_exclude_none=True,
        dependencies=[Depends(slot_for(JOB_ACTION))],
        openapi_extra={"x-u8co-access": access_of(JOB_ACTION)},
    )
