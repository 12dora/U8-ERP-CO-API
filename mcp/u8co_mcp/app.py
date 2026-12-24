"""工具的执行：注入 U8 凭据、调 /v1/co、把结果和错误变成 MCP 工具结果。

工具失败（HTTP 错误、网络错误、参数不对、配置问题）都是 isError 的工具结果，不是 JSON-RPC 错误。
错误结果：{"status": HTTP 状态（本地失败为 0）, "error": {"code", "message", "retryable", ...}}。
"""

from __future__ import annotations

import datetime as dt
import hashlib
import logging
import re
import threading
import time
import uuid

from u8co_mcp import describe as desc
from u8co_mcp import identity, mgmt, report_uap
from u8co_mcp.app_errors import (
    SELECTORS,
    ToolFailure,
    UnknownTool,
    api_error,
    describe_selector,
    dry_run_requested,
    get_query_body,
    http_failure,
    local_failure,
    mgmt_unavailable,
    no_login_body,
    tool_result,
    unknown_outcome,
)
from u8co_mcp.app_login import login_body
from u8co_mcp.app_person import HOSTED_READS, hosted_tools, mgmt_as_person, read_as_person
from u8co_mcp.auth import TokenError, TokenProvider
from u8co_mcp.config import Config, ConfigError
from u8co_mcp.http import Api, Send, TransportError, make_transport, scrub
from u8co_mcp.schema import validate
from u8co_mcp.tools import GET_ROUTES, NO_LOGIN_ROUTES, load_guide, load_routes, route_entry, tool_list
from u8co_mcp.zone import today_in

log = logging.getLogger("u8co_mcp")

_KEY = re.compile(r"^[\x21-\x7e]{1,128}\Z")
_META_TTL_S = 60


class SecretSet:
    """供错误文本脱敏的已知密钥（口令、服务令牌）。HTTP 方式多个请求线程共用一个 App：写时复制，读的是快照。"""

    def __init__(self):
        self._lock = threading.Lock()
        self._items: frozenset[str] = frozenset()

    def add(self, value: str) -> None:
        self.update((value,))

    def update(self, values) -> None:
        with self._lock:
            self._items = self._items | frozenset(values)

    def snapshot(self) -> frozenset[str]:
        return self._items

    def __contains__(self, value: object) -> bool:
        return value in self._items


class App:
    def __init__(self, config: Config | None, send: Send | None = None, config_error: str = "", **hooks):
        self.config = config
        self.config_error = config_error
        self.today = hooks.get("today", self._today)
        self.new_key = hooks.get("new_key", lambda: str(uuid.uuid4()))
        self.clock = hooks.get("clock", time.monotonic)
        self.api = None
        self.tokens = None
        if config is not None and send is None:
            try:
                send = make_transport(config.ca_file)
            except ConfigError as exc:
                # ca_file 不可用：照常启动，工具返回 config_error。
                log.error("配置不可用：%s", exc)
                config, self.config, self.config_error = None, None, str(exc)
        if config is not None:
            self.tokens = TokenProvider(config.token, send, config.timeout_s, self.clock)
            self.api = Api(config.base_url, config.timeout_s, send, self.tokens, config.long_timeout_s)
            if config.http is not None:
                self.api.user_header = config.http.user_header
        self.secrets = SecretSet()
        # (取到的时间, 令牌指纹, 文档)。incoming 方式下各用户的令牌不同，缓存只给同一个令牌用，且 60 秒后重取
        # （令牌本服务不验签，靠 API 验）；其余方式令牌指纹为空，openapi 一直缓存。
        self._openapi: tuple[float, str, dict] | None = None
        self._meta: tuple[float, str, dict] | None = None

    def _today(self) -> dt.date:
        return today_in(self.config.timezone if self.config is not None else None)

    @property
    def read_only(self) -> bool:
        # 配置读不出来时按只读列工具：不暴露写工具。
        return self.config is None or self.config.read_only

    @property
    def incoming(self) -> bool:
        return self.tokens is not None and self.tokens.incoming

    def _base_tools(self) -> list[dict]:
        # incoming（HTTP 方式，多人共用）不用 u8 段的共用登录：只提供指南，以及经身份绑定服务以调用者本人执行的
        # 读取工具（配置了 person_proxy.accounts 时）和经营管理工具；不提供写入，无论 read_only 怎么配都一样。
        if self.incoming:
            return hosted_tools(self.config)
        tools = tool_list(self.read_only)
        return identity.with_identities(tools, self.config)

    def list_tools(self) -> list[dict]:
        return self._base_tools() + self._mgmt_tools()

    def _mgmt_tools(self, strict: bool = False) -> list[dict]:
        """配置启用了经营管理查询且当前令牌带对应声明时，返回 u8_mgmt_* 工具。

        列工具时（strict=False）拿不到令牌按没有处理；调用时（strict=True）照常抛出，结果里是 token_failed。"""
        cfg = self.config.mgmt if self.config is not None else None
        if cfg is None or not cfg.enabled or self.tokens is None:
            return []
        try:
            token = self.tokens.token()
        except (ConfigError, TokenError) as exc:
            if strict:
                raise
            log.warning("取令牌失败，不列经营管理工具：%s", self.clean(str(exc)))
            return []
        return mgmt.tool_list(cfg) if mgmt.allowed(token, cfg) else []

    def call(self, name: str, args: object) -> dict:
        try:
            tool = self._find_tool(name)
        except ToolFailure as failure:
            return tool_result(failure.payload, True)
        except (ConfigError, TokenError) as exc:
            return tool_result(self._local_error(exc).payload, True)
        args = {} if args is None else args
        problem = validate(args, tool["inputSchema"])
        if problem:
            return tool_result(local_failure("bad_arguments", problem).payload, True)
        who = None
        try:
            who, args = identity.choose(self.config, name, args)
            with identity.acting(who):
                return tool_result(identity.tag(self._dispatch(name, args), self.config, who))
        except ToolFailure as failure:
            payload = failure.payload
        except (ConfigError, TokenError) as exc:
            payload = self._local_error(exc).payload
        except Exception as exc:  # 兜底：不把异常细节（可能含请求内容）回给模型
            log.error("工具 %s 内部错误：%s", name, type(exc).__name__)
            payload = local_failure("internal_error", "MCP 服务内部错误，详见 stderr 日志").payload
        return tool_result(identity.tag(payload, self.config, who), True)

    def _find_tool(self, name: str) -> dict:
        # 只在调经营管理工具时检查令牌声明，其余工具不取令牌。
        is_mgmt = name in mgmt.ROUTES
        tools = self._mgmt_tools(strict=True) if is_mgmt else self._base_tools()
        tool = next((t for t in tools if t["name"] == name), None)
        if tool is not None:
            return tool
        if self.incoming and not is_mgmt:
            raise UnknownTool(name)
        if name == "u8_write" or (is_mgmt and self.config is None):
            raise self._read_only_failure()
        if is_mgmt:
            raise mgmt_unavailable()
        raise UnknownTool(name)

    def _local_error(self, exc: Exception) -> ToolFailure:
        code = "config_error" if isinstance(exc, ConfigError) else "token_failed"
        return local_failure(code, self.clean(str(exc)))

    def _read_only_failure(self) -> ToolFailure:
        if self.config is None:
            return local_failure("config_error", self.config_error or "没有可用的配置")
        if not self.config.read_only:
            return local_failure("read_only", "所有身份都是只读，不能调用写路由")
        return local_failure("read_only", "当前配置 read_only=true，不能调用写路由")

    def _dispatch(self, name: str, args: dict) -> dict:
        if name == "u8_guide":
            return {"guide": load_guide()}
        if name == "u8_describe" and not any(args.get(k) for k in SELECTORS + ("op", "source")):
            return desc.catalog(list(load_routes()))
        if self.api is None:
            raise local_failure("config_error", self.config_error or "没有可用的配置")
        if name in mgmt.ROUTES:
            return self._mgmt(name, args)
        if self.incoming:
            # 托管方式从不构造 U8 登录：需要登录的读取经身份绑定服务以调用者本人执行，写入不提供。
            if name not in HOSTED_READS:
                raise local_failure("bad_arguments", f"托管方式没有工具 {name}")
            return read_as_person(self, name, args)
        handler = {
            "u8_describe": self._describe,
            "u8_read": self._read,
            "u8_write": self._write,
            "u8_resolve": self._resolve,
            "u8_idempotency_get": self._idem_get,
            report_uap.NAME: self._report_uap,
        }[name]
        return handler(args)

    # ---- 各工具 ----

    def _read(self, args: dict) -> dict:
        route = args["route"]
        body = args.get("body")
        if route in GET_ROUTES:
            return self._call(route, query=get_query_body(route, body) or None)
        if route in NO_LOGIN_ROUTES:
            return self._call(route, no_login_body(route, body))
        query = {}
        if args.get("fields"):
            query["fields"] = args["fields"]
        if args.get("compact", True):
            query["compact"] = "true"
        return self._call(route, self._login(body or {}), query=query)

    def _write(self, args: dict) -> dict:
        route = args["route"]
        body = dict(args["body"])
        dry_run = dry_run_requested(args, body)
        # 写路由都支持幂等键；正式写入没给键就自动生成，预演（含自动核销的计划模式）从不带键。
        key = args.get("idempotency_key")
        if key is not None and dry_run:
            raise local_failure("bad_arguments", "预演不能带 idempotency_key")
        if key is not None and not _KEY.match(key):
            raise local_failure("bad_arguments", "idempotency_key 必须是 1 到 128 个可见 ASCII 字符，不能含空格")
        if key is None and not dry_run:
            key = self.new_key()
        if dry_run:
            body["dry_run"] = True
        headers = {"Idempotency-Key": key} if key else None
        try:
            data = self._call(route, self._login(body), headers=headers, write=not dry_run)
        except ToolFailure as failure:
            if key:
                failure.payload["idempotency_key"] = key
            raise
        return dict(data, idempotency_key=key) if key else data

    def _resolve(self, args: dict) -> dict:
        body = {"items": args["items"]}
        for name in ("limit", "include_disabled"):
            if name in args:
                body[name] = args[name]
        return self._call("archives/resolve", self._login(body))

    def _idem_get(self, args: dict) -> dict:
        body = {"path": "/v1/co/" + args["route"], "key": args["key"]}
        return self._call("idempotency/get", self._login(body))

    def _report_uap(self, args: dict) -> dict:
        try:
            route, body = report_uap.build_call(args)
        except report_uap.ArgsError as exc:
            raise local_failure("bad_arguments", str(exc), field=exc.field) from None
        return self._call(route, self._login(body))

    def _mgmt(self, name: str, args: dict) -> dict:
        assert self.config is not None and self.config.mgmt is not None
        granted = mgmt.token_accounts(self.tokens.token(), self.config.mgmt) if self.tokens is not None else None
        if self.incoming or self.config.mgmt.person_proxy is not None:
            return mgmt_as_person(self, name, args, granted)
        try:
            route, body, passwords = mgmt.build_body(self.config.mgmt, name, args, self.today(), granted)
        except mgmt.MgmtArgsError as exc:
            raise local_failure("bad_arguments", str(exc), field=exc.field) from None
        self.secrets.update(passwords)
        return self._call(route, body)

    def _describe(self, args: dict, fields=None) -> dict:
        """fields：取 meta/fields 的函数（ask → 结果），缺省以本服务的登录调 API；托管方式经身份绑定服务。"""
        given = describe_selector(args)
        if given == "route":
            entry = route_entry(args["route"])
            if entry is None:
                raise local_failure("bad_arguments", "没有这个路由，不带参数调用 u8_describe 看全部路由")
            return desc.describe_route(self._openapi_doc(), entry, entry["access"] == "write")
        meta = self._meta_doc()
        if given == "gl":
            return self._with_fields(desc.describe_gl(meta), {"gl": True}, fields)
        if given == "type":
            found = desc.describe_kind(meta, args["type"])
            what, pool = "单据类型", "kinds"
            ask = {k: args[k] for k in ("type", "op", "source") if args.get(k)}
        else:
            found = desc.describe_archive(meta, args["archive"])
            what, pool = "档案类型", "archives"
            ask = {"archive": args["archive"]}
        if found is None:
            raise local_failure("bad_arguments", f"没有这个{what}，可用：{'、'.join(desc.names(meta, pool))}")
        return self._with_fields(found, ask, fields)

    def _with_fields(self, out: dict, ask: dict, fetch=None) -> dict:
        """并上 meta/fields（当前账套模板的字段中文名、类型、必填、枚举）。失败时带 fields_error，其余照常返回。"""
        try:
            fields = fetch(ask) if fetch is not None else self._call("meta/fields", self._login(ask))
        except ToolFailure as failure:
            return dict(out, fields_error=failure.payload)
        except (ConfigError, TokenError) as exc:  # 例如没有 U8 口令：meta 不需要登录，fields 需要
            return dict(out, fields_error=self._local_error(exc).payload)
        out = dict(out, fields={k: v for k, v in fields.items() if k != "ok"})
        return desc.fit_fields(out)

    # ---- 公共 ----

    def _login(self, body: dict) -> dict:
        if self.incoming:  # 纵深防御：托管方式从不构造 U8 登录
            raise local_failure("config_error", "托管方式不使用本服务的 U8 登录")
        return login_body(self.config, body, self.today(), self.secrets, identity.acting_identity())

    def _call(self, route: str, body: dict | None = None, query=None, headers=None, write: bool = False) -> dict:
        method = "GET" if route in GET_ROUTES else "POST"
        assert self.api is not None
        try:
            resp = self.api.request(method, "/v1/co/" + route, body, query, headers)
        except TransportError as exc:
            raise self._transport_failure(exc, write) from None
        data = resp.json()
        if 200 <= resp.status < 300:
            if isinstance(data, dict):
                return data
            if write:
                raise http_failure(resp, unknown_outcome("服务返回了无法解析的 2xx 响应"))
            error = {"code": "bad_response", "message": "服务返回了无法解析的 2xx 响应", "retryable": False}
            raise http_failure(resp, error)
        error = api_error(resp, data, write)
        # 纵深防御：接口错误文本里如果带出了口令或令牌，也换成 ***。
        raise http_failure(resp, {k: self.clean(v) if isinstance(v, str) else v for k, v in error.items()})

    def _transport_failure(self, exc: TransportError, write: bool) -> ToolFailure:
        message = self.clean(str(exc))
        if write and exc.sent:
            return ToolFailure({"status": 0, "error": unknown_outcome(f"请求可能已送达但没有收到响应（{message}）")})
        return local_failure("unavailable", f"连不上 U8 CO 接口（{message}）", retryable=True)

    def clean(self, text: str) -> str:
        secrets = set(self.secrets.snapshot())
        if self.tokens is not None:
            secrets |= self.tokens.secrets()
        return scrub(text, secrets)

    def _openapi_doc(self) -> dict:
        now = self.clock()
        owner = self._token_mark()
        cached = self._openapi  # 只读一次：HTTP 方式多线程共用本对象
        if cached is not None and cached[1] == owner and (not owner or now - cached[0] < _META_TTL_S):
            return cached[2]
        assert self.api is not None
        try:
            resp = self.api.request("GET", "/v1/openapi.json")
        except TransportError as exc:
            raise self._transport_failure(exc, False) from None
        data = resp.json()
        if resp.status != 200 or not isinstance(data, dict):
            error = api_error(resp, data)
            raise http_failure(resp, {k: self.clean(v) if isinstance(v, str) else v for k, v in error.items()})
        self._openapi = (now, owner, data)
        return data

    def _meta_doc(self) -> dict:
        now = self.clock()
        owner = self._token_mark()
        cached = self._meta  # 只读一次：HTTP 方式多线程共用本对象
        if cached is not None and now - cached[0] < _META_TTL_S and cached[1] == owner:
            return cached[2]
        meta = self._call("meta")
        self._meta = (now, owner, meta)
        return meta

    def _token_mark(self) -> str:
        if self.tokens is None or not self.tokens.incoming:
            return ""
        return hashlib.sha256(self.tokens.token().encode("utf-8")).hexdigest()
