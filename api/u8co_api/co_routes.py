"""/v1/co 路由和只给已认证调用方看的 OpenAPI 文档。"""

import functools
import inspect
import threading

from fastapi import APIRouter, Depends, FastAPI, Request

from u8co_api.auth import Caller, caller_key
from u8co_api.co_access import ACCOUNT_OPS, WRITE, access_note, access_of
from u8co_api.co_call import COMPACT_QUERY, FIELDS_QUERY, View, call_route
from u8co_api.co_dryrun import OPENAPI_FLAG
from u8co_api.co_dryrun import supports as dry_run_supported
from u8co_api.co_idem import idempotency_openapi
from u8co_api.co_meta import META_ACTION, register_meta  # 字段元数据
from u8co_api.co_models import CoHealthOut, ErrorBody
from u8co_api.co_routes_accounts import (  # 测试账套维护
    ACCOUNT_DRY_RUN_ACTIONS,
    ACCOUNT_POST_ROUTES,
    account_dry_run_dep,
    register_account_gets,
)
from u8co_api.co_routes_ai import AI_ROUTES  # 档案名称解析、幂等结果查询
from u8co_api.co_routes_arap_proc import ARAP_PROC_ROUTES  # 应收应付处理
from u8co_api.co_routes_arap_proc_list import ARAP_PROC_LIST_ROUTES  # 应收应付处理记录（事件源）
from u8co_api.co_routes_arap_voucher import ARAP_VOUCHER_ROUTES  # 应收 / 应付制单、取消制单
from u8co_api.co_routes_arc_person import ARC_PERSON_ROUTES  # 人员设置 / 取消业务员
from u8co_api.co_routes_attach import ATTACH_ROUTES  # 凭证、单据附件列表
from u8co_api.co_routes_compat import COMPAT_ROUTES  # U8 兼容性自检
from u8co_api.co_routes_compose import COMPOSE_ROUTES  # 复合写入（单事务多步）
from u8co_api.co_routes_fa_change import FA_CHANGE_ROUTES  # 固定资产变动单新增
from u8co_api.co_routes_gl_arc import GL_ARC_ROUTES
from u8co_api.co_routes_gl_cash_flow import GL_CASH_FLOW_ROUTES  # 现金流量录入
from u8co_api.co_routes_gl_copy import GL_COPY_ROUTES  # 复制凭证
from u8co_api.co_routes_gl_net import GL_NET_ROUTES  # 凭证整理、总账选项修改（测试账套）
from u8co_api.co_routes_gl_transfer import GL_TRANSFER_ROUTES  # 期间损益结转、自定义转账（测试账套）
from u8co_api.co_routes_ia_estimate import IA_ESTIMATE_ROUTES  # 存货核算暂估成本录入（测试账套）
from u8co_api.co_routes_ia_voucher import IA_VOUCHER_ROUTES  # 存货核算制单、取消制单（测试账套）
from u8co_api.co_routes_ic import IC_WRITE_ROUTES  # 按卖方单据生成买方单据
from u8co_api.co_routes_idem_status import IDEM_STATUS_ROUTES  # 幂等键执行判定（幂等台账）
from u8co_api.co_routes_lookup import LOOKUP_ROUTES  # 字段标签、单据查询、批量读取
from u8co_api.co_routes_meta_accounts import META_ACCOUNTS_ACTION, register_meta_accounts  # 账套清单
from u8co_api.co_routes_mgmt import MGMT_ROUTES  # 经营管理查询（多账套，经营管理权限）
from u8co_api.co_routes_notes_proc import NOTES_PROC_ROUTES  # 票据处理
from u8co_api.co_routes_notes_read import NOTES_READ_ROUTES  # 票据读取
from u8co_api.co_routes_notes_reg import NOTES_REG_ROUTES  # 应收票据登记、删除
from u8co_api.co_routes_openings import OPENING_ROUTES  # 采购期初记账；应收应付期初单据
from u8co_api.co_routes_parity_profile import (  # 账套设置指纹与单据画像
    PARITY_PROFILE_ROUTES_TABLE,
    SETTINGS_FP_ACTION,
    register_settings_fingerprint,
)
from u8co_api.co_routes_periods import IA_ROUTES, PERIOD_ROUTES  # 月末结账；存货核算记账、期末处理
from u8co_api.co_routes_perm import PERM_ROUTES  # 有效权限（自己的、指定操作员的）
from u8co_api.co_routes_reports import REPORT_ROUTES  # 只读报表
from u8co_api.co_routes_stats import register_stats  # 调用统计（GET，调用统计权限）
from u8co_api.co_routes_stock import STOCK_ROUTES  # 取消货位
from u8co_api.co_routes_tax_fix import TAX_FIX_ROUTES  # 销售发票行税额拆分修正
from u8co_api.co_routes_view import VIEW_ROUTES  # 按显示模板读取单据
from u8co_api.co_service import ensure_co, run_health
from u8co_api.co_table import ROUTES, TAG_CO
from u8co_api.deps import current_caller as _caller
from u8co_api.http import UnicodeJSONResponse
from u8co_api.openapi_document import assemble, finish

_ERROR_CODES = (400, 401, 403, 404, 409, 422, 429, 500, 502, 503, 504)
_ERRORS = {code: {"model": ErrorBody} for code in _ERROR_CODES}
_DOCUMENT_LOCK = threading.Lock()
ACCESS_KEY = "x-u8co-access"
# 全部 POST 路由（注册顺序即文档顺序）。GET 的 health、meta、stats/* 另外注册。
POST_ROUTES = (
    ROUTES
    + GL_ARC_ROUTES
    + REPORT_ROUTES
    + ATTACH_ROUTES
    + VIEW_ROUTES
    + NOTES_READ_ROUTES
    + NOTES_REG_ROUTES
    + NOTES_PROC_ROUTES
    + ARAP_VOUCHER_ROUTES
    + ARAP_PROC_ROUTES
    + ARAP_PROC_LIST_ROUTES
    + OPENING_ROUTES
    + PERIOD_ROUTES
    + IA_ROUTES
    + IA_VOUCHER_ROUTES
    + IA_ESTIMATE_ROUTES
    + FA_CHANGE_ROUTES
    + GL_COPY_ROUTES
    + GL_CASH_FLOW_ROUTES
    + ARC_PERSON_ROUTES
    + GL_TRANSFER_ROUTES
    + GL_NET_ROUTES
    + AI_ROUTES
    + IDEM_STATUS_ROUTES
    + LOOKUP_ROUTES
    + PARITY_PROFILE_ROUTES_TABLE
    + COMPAT_ROUTES
    + IC_WRITE_ROUTES
    + MGMT_ROUTES
    + PERM_ROUTES
    + STOCK_ROUTES
    + TAX_FIX_ROUTES
    + ACCOUNT_POST_ROUTES
    + COMPOSE_ROUTES
)
def register_co_routes(app: FastAPI) -> None:
    app.router.routes.extend(_co_router().routes)


@functools.cache
def _co_router() -> APIRouter:
    # 路由只经 request.app.state 取配置、桥和限流，与具体应用无关：每个进程只建一次
    # （每条路由的 pydantic 建模约 10 ms，一百多条约 1.5 s）。include_router 会在各应用首个请求时重建，省不下来。
    # 共享的路由不读 app.dependency_overrides（本项目不用）；响应类在这里显式给出，与应用缺省一致。
    router = APIRouter(default_response_class=UnicodeJSONResponse)
    for route in POST_ROUTES:
        _add_post(router, route)
    # 字段元数据、账套清单与账套设置指纹（GET，不传口令、不登录 U8）。
    register_meta(router, _ERRORS, co_slot(META_ACTION))
    register_meta_accounts(router, _ERRORS, co_slot(META_ACCOUNTS_ACTION))
    register_settings_fingerprint(router, _ERRORS, co_slot(SETTINGS_FP_ACTION))
    router.add_api_route(
        "/v1/co/health",
        co_health,
        methods=["GET"],
        response_model=CoHealthOut,
        responses=_ERRORS,
        summary="CO 桥健康检查",
        description="检查 CO 桥是否可达。\n\n**错误**\n- 桥不可达：503 `unavailable`。\n\n" + access_note("co:health"),
        tags=[TAG_CO],
        operation_id="coHealth",
        response_model_exclude_none=True,
        dependencies=[Depends(co_health_slot)],
        openapi_extra={ACCESS_KEY: access_of("co:health")},
    )
    register_stats(router, _ERRORS)
    register_account_gets(router, _ERRORS, co_slot)
    router.add_api_route(
        "/v1/openapi.json",
        co_openapi,
        methods=["GET"],
        responses=_ERRORS,
        summary="CO 接口 OpenAPI",
        description="任意已认证调用方都可以读取，不要求读写权限。只包含 /v1/co。",
        tags=[TAG_CO],
        operation_id="coOpenApi",
        dependencies=[Depends(_caller)],
    )
    return router


def route_catalog() -> dict[str, tuple[str, bool]]:
    """调用统计和审计里的接口标识（co:<路由模板>） → （中文名, 是否写入）。"""
    found = {}
    for route in _co_router().routes:
        if not route.path.startswith("/v1/co/"):
            continue
        access = (route.openapi_extra or {}).get(ACCESS_KEY)
        write = access == WRITE or (access == ACCOUNT_OPS and "POST" in route.methods)
        found["co:" + route.path.removeprefix("/v1/co/")] = (route.summary, write)
    return found


def co_slot(action: str):
    # 每条路由一个依赖：先按读写分级检查权限，再占在途名额。
    # 调用方名额按「信任项:客户端」计：同一发行者下的多个机器客户端各算各的，互不挤占。
    # 令牌有 sub 时再按 sub 分开（auth.caller_key），同一客户端下的用户各算各的。
    def slot(request: Request, caller: Caller = Depends(_caller)):
        ensure_co(request, caller, action)
        state = request.app.state
        with state.co_global_limit.slot("co"):
            with state.co_limit.slot(caller_key(caller)):
                yield

    return slot


def co_health_slot(request: Request, caller: Caller = Depends(_caller)):
    # 健康检查占用全局在途名额，但不计入调用方每分钟次数。
    ensure_co(request, caller, "co:health")
    with request.app.state.co_global_limit.slot("co"):
        yield


def co_health(request: Request, caller: Caller = Depends(_caller)) -> CoHealthOut:
    return run_health(request, caller)


def co_openapi(request: Request) -> dict:
    return co_document(request.app)


def co_document(app: FastAPI, docs_url: str | None = None) -> dict:
    # docs_url：文档站点根地址，缺省取配置的 U8CO_DOCS_URL（Settings.docs_url）；空串表示保留相对地址（离线导出）。
    # 加锁：冷进程上并发的首批请求只生成一次（生成约 2 s，functools.cache 本身不防并发重复计算）。
    with _DOCUMENT_LOCK:
        cached = _co_document(app.title, app.version, app.openapi_version)
    settings = app.state.settings
    return finish(cached, settings.accounts, settings.docs_url if docs_url is None else docs_url)


@functools.cache
def _co_document(title: str, version: str, openapi_version: str) -> dict:
    # 只由进程内共用的 /v1/co 路由决定（账套说明、文档地址除外，由 co_document 按应用填）：每个进程生成一次。
    return assemble(title, version, openapi_version, _co_router().routes)


def _add_post(router: APIRouter, route) -> None:
    deps = [Depends(co_slot(route.action))]
    if route.action in ACCOUNT_DRY_RUN_ACTIONS:
        deps.append(Depends(account_dry_run_dep))
    router.add_api_route(
        route.path,
        _endpoint(route),
        methods=["POST"],
        response_model=route.out_model,
        response_model_exclude_none=not route.keep_null,
        response_model_exclude_unset=route.keep_null,
        responses=_ERRORS,
        summary=route.summary,
        description=route.description + "\n\n" + access_note(route.action),
        tags=[route.tag],
        operation_id=route.operation_id,
        dependencies=deps,
        openapi_extra=_openapi_extra(route),
    )


def _openapi_extra(route) -> dict:
    # 读写分级（x-u8co-access）；支持预演的写路由标 x-u8co-dry-run（co_dryrun 据此改写 200 响应）；
    # 写路由在文档里补 Idempotency-Key 头（co_idem）。
    extra: dict = {ACCESS_KEY: access_of(route.action)}
    if dry_run_supported(route):
        extra[OPENAPI_FLAG] = True
    extra.update(idempotency_openapi(route.bridge_path) or {})
    return extra


def _endpoint(route):
    def endpoint(
        body,
        request: Request,
        fields: str | None = FIELDS_QUERY,
        compact: bool = COMPACT_QUERY,
        caller: Caller = Depends(_caller),
    ):
        return call_route(route, request, caller, body, View(fields, compact))

    endpoint.__name__ = route.operation_id
    _annotate_body(endpoint, route.body_model)
    return endpoint


def _annotate_body(endpoint, model) -> None:
    # 局部变量不能写进注解。注册前把 body 标成具体模型。
    signature = inspect.signature(endpoint)
    params = []
    for name, param in signature.parameters.items():
        if name == "body":
            param = param.replace(annotation=model)
        params.append(param)
    endpoint.__signature__ = signature.replace(parameters=params)
    endpoint.__annotations__["body"] = model
    endpoint.__annotations__.pop("return", None)
