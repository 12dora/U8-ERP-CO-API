"""组装 /v1/co 的 OpenAPI 文档（运行时 /v1/openapi.json 与离线导出共用）。

assemble 由路由生成一次（进程内缓存，见 co_routes.co_document）：只留 /v1/co 路径和用到的组件、补认证、
预演响应（co_dryrun）、模块分组和文档链接等（openapi_docs）、去掉口令示例。
finish 按应用填账套说明（info.description）和文档站点根地址。
"""

from __future__ import annotations

import copy

from fastapi.openapi.utils import get_openapi

from u8co_api.co_dryrun import document as document_dry_run
from u8co_api.openapi_docs import apply as document_docs
from u8co_api.openapi_docs import set_base

_METHODS = {"get", "post", "put", "delete", "patch", "head", "options", "trace"}
_REF = "#/components/schemas/"
# 整份文档的说明：只写入口，通用约定（认证、错误码、重试、写入分级、预演、幂等）在文档站「入门」模块
# （externalDocs），各操作的细则在各自的文档页（说明末行「文档：」）。{accounts} 换成账套一行。
DESCRIPTION = """\
通过 HTTP 调用用友 U8 的业务组件（/v1/co）：单据、凭证、档案和报表的读写与审核。
- {accounts}
- 认证（`Authorization: Bearer <JWT>`，读 `u8co_read`、写 `u8co_write`）、错误码、重试与 504 `outcome_unknown`、\
写入分级（403 `feature_disabled`、`test_account_only`）、预演和幂等：见文档「入门」（externalDocs）。
- 操作按文档模块分组：[单据通用](#tag/单据通用)（按 type 区分单据的通用接口）、\
各业务模块（如 [销售](#tag/销售)、[应收应付](#tag/应收应付)、[报表](#tag/报表)）和 [系统](#tag/系统)。
- 每个操作的说明末行「文档：」是它的文档页；单据和档案的请求体按 type、archive 分支列出可写字段。
"""
EMPTY_ACCOUNTS = "账套白名单（环境变量 U8CO_ACCOUNTS）为空，所有业务调用都返回 403。"


def describe(accounts: tuple[str, ...]) -> str:
    if accounts:
        line = "允许的账套（环境变量 U8CO_ACCOUNTS）：" + "、".join(accounts) + "。"
    else:
        line = EMPTY_ACCOUNTS
    return describe_with(line)


def describe_with(accounts_line: str) -> str:
    return DESCRIPTION.replace("{accounts}", accounts_line)


def finish(cached: dict, accounts: tuple[str, ...], docs_url: str) -> dict:
    """缓存文档的副本，填上账套说明；docs_url 非空时文档链接换成它开头的绝对地址。"""
    document = copy.deepcopy(cached)
    document.setdefault("info", {})["description"] = describe(accounts)
    set_base(document, docs_url)
    return document


def assemble(title: str, version: str, openapi_version: str, routes: list) -> dict:
    document = get_openapi(title=title, version=version, openapi_version=openapi_version, routes=routes)
    paths = {path: item for path, item in document.get("paths", {}).items() if path.startswith("/v1/co/")}
    _stamp_security(paths)
    document["paths"] = paths
    document["components"] = {
        "schemas": _keep_schemas(document, paths),
        "securitySchemes": {"bearerAuth": {"type": "http", "scheme": "bearer", "bearerFormat": "JWT"}},
    }
    document["security"] = [{"bearerAuth": []}]
    document_dry_run(paths, document["components"]["schemas"])
    # 模块分组、文档链接、按类型的请求体、示例、错误响应（数据来自文档站点，见 openapi_docs）。
    document_docs(document)
    if not str(document.get("openapi", "")).startswith("3.1"):
        document["openapi"] = "3.1.0"
    _strip_examples(document)
    return document


def _stamp_security(paths: dict) -> None:
    for item in paths.values():
        for method, operation in item.items():
            if method in _METHODS and isinstance(operation, dict):
                operation["security"] = [{"bearerAuth": []}]


def _keep_schemas(document: dict, paths: dict) -> dict:
    schemas = (document.get("components") or {}).get("schemas") or {}
    needed: set[str] = set()
    _names(paths, needed)
    seen: set[str] = set()
    while needed - seen:
        name = next(iter(needed - seen))
        seen.add(name)
        _names(schemas.get(name, {}), needed)
    return {name: schemas[name] for name in sorted(needed) if name in schemas}


def _names(node: object, found: set[str]) -> None:
    if isinstance(node, dict):
        ref = node.get("$ref")
        if isinstance(ref, str) and ref.startswith(_REF):
            found.add(ref.removeprefix(_REF))
        for value in node.values():
            _names(value, found)
    elif isinstance(node, list):
        for item in node:
            _names(item, found)


def _strip_examples(node: object) -> None:
    if isinstance(node, dict):
        _drop_password_key(node.get("examples"))
        _seal_password(node)
        for value in node.values():
            _strip_examples(value)
    elif isinstance(node, list):
        for item in node:
            _strip_examples(item)


def _drop_password_key(examples: object) -> None:
    if not isinstance(examples, list):
        return
    for item in examples:
        if isinstance(item, dict):
            item.pop("password", None)


def _seal_password(schema: dict) -> None:
    props = schema.get("properties")
    if not isinstance(props, dict):
        return
    secret = props.get("password")
    if not isinstance(secret, dict):
        return
    secret["writeOnly"] = True
    secret.pop("example", None)
    secret.pop("examples", None)
    secret.pop("default", None)
