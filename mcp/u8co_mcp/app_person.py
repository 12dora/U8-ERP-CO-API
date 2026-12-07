"""incoming 方式经身份绑定服务以调用者本人的 U8 操作员执行：经营管理查询，以及 person_proxy.accounts 账套上的
通用读取工具（u8_describe、u8_read、u8_resolve、u8_report_uap）。本服务在这种方式下从不构造 U8 登录。"""

from __future__ import annotations

import copy
from typing import TYPE_CHECKING

from u8co_mcp import mgmt, person, report_uap
from u8co_mcp.app_errors import ToolFailure, local_failure, no_login_body
from u8co_mcp.config import Config, PersonProxyConfig, read_secret_file
from u8co_mcp.tools import GET_ROUTES, NO_LOGIN_ROUTES, tool_list

if TYPE_CHECKING:
    from u8co_mcp.app import App

# 托管方式列出的通用工具（u8_guide 总有；其余要配置 person_proxy.accounts）。不含写入和按幂等键查写入结果。
HOSTED_TOOLS = ("u8_guide", "u8_describe", "u8_read", "u8_resolve", report_uap.NAME)
# 带 acc 参数、经身份绑定服务执行的工具
HOSTED_READS = HOSTED_TOOLS[1:]


def hosted_accounts(config: Config | None) -> tuple[str, ...]:
    """托管方式通用读取工具可查的账套；为空时不提供这些工具。"""
    proxy = config.person_proxy if config is not None else None
    return proxy.accounts if proxy is not None else ()


def hosted_tools(config: Config | None) -> list[dict]:
    """incoming 方式的通用工具。配置了 person_proxy.accounts 时加上读取工具，各带 acc 参数：只有一个账套时可省略；
    u8_describe 总可省略（目录、路由结构不分账套，只有查字段要账套）。"""
    accounts = hosted_accounts(config)
    names = HOSTED_TOOLS if accounts else HOSTED_TOOLS[:1]
    tools = [t for t in tool_list(True) if t["name"] in names]
    return [_with_acc(t, accounts) if t["name"] in HOSTED_READS else t for t in tools]


def _with_acc(tool: dict, accounts: tuple[str, ...]) -> dict:
    out = copy.deepcopy(tool)
    schema = out["inputSchema"]
    which = f"缺省 {accounts[0]}" if len(accounts) == 1 else "、".join(accounts)
    if tool["name"] == "u8_describe":
        text = f"账套号（{which}），只有查字段（type、archive、gl）时用"
    else:
        text = f"账套号（{which}）；以你本人在该账套绑定的 U8 操作员执行"
        if len(accounts) > 1:
            schema["required"] = [*schema.get("required", []), "acc"]
    schema["properties"]["acc"] = {"type": "string", "enum": list(accounts), "description": text}
    return out


def read_as_person(app: App, name: str, args: dict) -> dict:
    """托管方式的通用读取。不需要登录的路由（health、meta、compat/status、openapi）带调用者的令牌直接调 API；
    需要登录的一律经身份绑定服务，以调用者本人在 acc 账套绑定的 U8 操作员执行。"""
    plain = {k: v for k, v in args.items() if k != "acc"}
    if name == "u8_describe":
        return app._describe(plain, fields=lambda ask: _via_proxy(app, _acc(app, args, "查字段"), "meta/fields", ask))
    acc = _acc(app, args)
    if name == "u8_read":
        return _read(app, acc, plain)
    if name == "u8_resolve":
        body = {"items": plain["items"]}
        body.update({k: plain[k] for k in ("limit", "include_disabled") if k in plain})
        return _via_proxy(app, acc, "archives/resolve", body)
    try:
        route, body = report_uap.build_call(plain)
    except report_uap.ArgsError as exc:
        raise local_failure("bad_arguments", str(exc), field=exc.field) from None
    return _via_proxy(app, acc, route, body)


def _acc(app: App, args: dict, purpose: str = "") -> str:
    """purpose：acc 可省略的用途（u8_describe 查字段）；有多个账套而没给 acc 时按参数错误拒绝，不发请求。"""
    proxy = _proxy(app)
    acc = args.get("acc")
    if acc is None and len(proxy.accounts) == 1:
        return proxy.accounts[0]
    if acc is None and purpose:
        raise local_failure("bad_arguments", f"{purpose}需要指定 acc（账套号）", field="acc")
    if acc not in proxy.accounts:
        # schema 已经限定；这里再兜底，绝不发往未配置的账套。
        raise local_failure("bad_arguments", f"acc 必须是 {'、'.join(proxy.accounts)} 之一", field="acc")
    return acc


def _read(app: App, acc: str, args: dict) -> dict:
    route = args["route"]
    body = args.get("body")
    if route in GET_ROUTES:
        if body:
            raise local_failure("bad_arguments", f"{route} 是 GET，不带 body")
        return app._call(route)
    if route in NO_LOGIN_ROUTES:
        return app._call(route, no_login_body(route, body))
    query = {}
    if args.get("fields"):
        query["fields"] = args["fields"]
    if args.get("compact", True):
        query["compact"] = "true"
    return _via_proxy(app, acc, route, body or {}, query)


def _via_proxy(app: App, acc: str, route: str, body: dict, query: dict | None = None) -> dict:
    """一次请求交给身份绑定服务；body 里不许带登录字段（本地拒绝，不发出）。"""
    bad = person.login_keys(body)
    if bad:
        raise local_failure("bad_arguments", f"body 不能带 {', '.join(bad)}：账套和操作员由身份绑定服务按你本人的绑定注入")
    proxy = _proxy(app)
    try:
        return person.read(proxy, app.api.send, _tokens(app, proxy), (acc, route, body, query or {}))
    except person.ProxyFailure as failure:
        raise _clean_failure(app, failure) from None


def mgmt_as_person(app: App, name: str, args: dict, granted: frozenset[str] | None) -> dict:
    """一次请求经身份绑定服务以调用者本人的 U8 操作员查询全部账套；多账套全有或全无，
    身份绑定服务任一账套不通过就整体失败，本服务不按账套拆分、不拼接结果。"""
    assert app.config is not None and app.config.mgmt is not None
    proxy = _proxy(app)
    try:
        route, accs, body = mgmt.person_request(app.config.mgmt, name, args, granted)
    except mgmt.MgmtArgsError as exc:
        raise local_failure("bad_arguments", str(exc), field=exc.field) from None
    try:
        return person.call(proxy, app.api.send, _tokens(app, proxy), (accs, route, body))
    except person.ProxyFailure as failure:
        cleaned = _clean_failure(app, failure)
        cleaned.payload["error"]["accounts"] = accs
        raise cleaned from None


def _proxy(app: App) -> PersonProxyConfig:
    proxy = app.config.person_proxy if app.config is not None else None
    if proxy is None or not app.incoming or app.api is None:
        # 配置解析已保证 incoming 用到时必有 person_proxy；这里再兜底，绝不退回共用登录。
        raise local_failure("config_error", "没有配置身份绑定服务（person_proxy）")
    return proxy


def _tokens(app: App, proxy: PersonProxyConfig) -> tuple[str, str]:
    """(服务令牌, 调用者本次请求的令牌)。调用者令牌取自当前请求的上下文，各请求互不影响。"""
    service_token = read_secret_file(proxy.token_file, "身份绑定服务令牌")
    app.secrets.add(service_token)
    assert app.tokens is not None
    return service_token, app.tokens.token()


def _clean_failure(app: App, failure: person.ProxyFailure) -> ToolFailure:
    error = {k: app.clean(v) if isinstance(v, str) else v for k, v in failure.payload["error"].items()}
    return ToolFailure({"status": failure.payload["status"], "error": error})
