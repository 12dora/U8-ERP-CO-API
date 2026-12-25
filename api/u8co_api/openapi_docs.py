"""OpenAPI 文档的后处理（只改文档，不改运行时校验）：模块分组、文档链接、按类型的请求体、示例、错误响应。

数据来自文档站点（scripts/docs/sync_api_docs.py 生成，提交进仓库，随包发布）：
  openapi_docs.json    路由 → 模块（tag）、文档页与锚点、接口卡片（用途句、请求示例）；模块顺序同 docs/nav.json
  openapi_fields.json  单据各操作、档案的可写字段（见 openapi_variants）

文档链接缺省是相对站点根的地址（离线导出的 openapi.json 放在站点根，相对地址直接可用）；
配置了 U8CO_DOCS_URL（Settings.docs_url，站点根地址）时，运行时的 /v1/openapi.json 换成绝对地址（set_base）。
"""

from __future__ import annotations

import copy
import functools
import json
from collections import Counter
from pathlib import Path

from u8co_api import openapi_variants

HERE = Path(__file__).resolve().parent
DOCS_FILE = "openapi_docs.json"
FIELDS_FILE = "openapi_fields.json"
PREFIX = "/v1/co/"
# 整份文档的 externalDocs：文档站「入门」的第一页（认证、错误码、写入分级等通用约定从这里读起）。
START_PAGE = "guide/quickstart.html"
DOC_LINE = "文档："
OTHER_MODULE = "其他"
OTHER_NOTE = "还没有写进文档的接口。"
# 每个操作都列出的错误响应（共用 ErrorBody：code、message、retryable、field、hint、detail）。
ERROR_CODES = ("400", "401", "403", "404", "409", "429", "503", "504")
ERROR_REF = "#/components/schemas/ErrorBody"
DISC_FIELDS = ("type", "archive", "flag")
# OpenAPI 路径项里的 HTTP 方法键。
HTTP_METHODS = {"get", "post", "put", "delete", "patch", "head", "options", "trace"}


@functools.cache
def load(name: str) -> dict:
    path = HERE / name
    if not path.exists():
        return {}
    return json.loads(path.read_text(encoding="utf-8"))


def operations(document: dict) -> list[tuple[str, dict]]:
    """（路径, 操作）。"""
    found = []
    for path, item in (document.get("paths") or {}).items():
        for method, operation in item.items():
            if method in HTTP_METHODS and isinstance(operation, dict):
                found.append((path, operation))
    return found


def card_link(entry: dict, value: str | None = None) -> str:
    """路由的文档地址（相对站点根）：有区分值时取写明该值的卡片，否则取路由的主卡片。"""
    for card in entry.get("cards") or []:
        values = card.get("values") or []
        if value is not None and value in values:
            anchors = card.get("anchors") or [card["anchor"]]
            return f"{card['page']}#{anchors[values.index(value)]}"
    return f"{entry['page']}#{entry['anchor']}" if entry.get("page") else ""


def _route(path: str) -> dict:
    return (load(DOCS_FILE).get("routes") or {}).get(path.removeprefix(PREFIX)) or {}


def _external(url: str) -> dict:
    return {"url": url, "description": "接口文档"}


def _link(operation: dict, url: str) -> None:
    operation["externalDocs"] = _external(url)
    text = str(operation.get("description") or "").rstrip()
    operation["description"] = (text + "\n\n" if text else "") + DOC_LINE + url


def _errors(operation: dict) -> None:
    responses = operation.setdefault("responses", {})
    for code in ERROR_CODES:
        if code not in responses:
            responses[code] = {"description": "错误",
                               "content": {"application/json": {"schema": {"$ref": ERROR_REF}}}}


def _example_name(value: dict) -> str:
    parts = [str(value[k]) for k in DISC_FIELDS if isinstance(value.get(k), str)]
    if isinstance(value.get("source_type"), str):
        parts.append(value["source_type"])
    return "_".join(parts) or "example"


SECRET_KEYS = ("password", "password_enc")


def _without_secrets(value: object) -> object:
    """示例的副本，去掉任意层的口令键（如多账套请求 logins[] 里的 password）。"""
    if isinstance(value, dict):
        return {k: _without_secrets(v) for k, v in value.items() if k not in SECRET_KEYS}
    if isinstance(value, list):
        return [_without_secrets(item) for item in value]
    return copy.deepcopy(value)


def _examples(operation: dict, entry: dict) -> None:
    """请求示例取自文档卡片，按区分值命名；写明区分值的卡片优先，同名只留第一个；去掉口令。"""
    cards = sorted(entry.get("cards") or [], key=lambda card: not card.get("values"))
    found: dict[str, dict] = {}
    for card in cards:
        value = card.get("example")
        if not isinstance(value, dict):
            continue
        name = _example_name(value)
        if name not in found:
            # 口令不进文档（同 openapi_document._strip_examples）：调用时照常必填。
            found[name] = {"summary": card.get("purpose") or name, "value": _without_secrets(value)}
    content = ((operation.get("requestBody") or {}).get("content") or {}).get("application/json")
    if found and isinstance(content, dict):
        content["examples"] = found


def _tags(used: list[str]) -> list[dict]:
    modules = [m for m in load(DOCS_FILE).get("modules") or [] if m.get("name") in used]
    names = {m["name"] for m in modules}
    tags = [{"name": m["name"], "description": m.get("description") or ""} for m in modules]
    if any(name not in names for name in used):
        tags.append({"name": OTHER_MODULE, "description": OTHER_NOTE})
    return tags


def _variant_link(path: str, value: str) -> dict | None:
    entry = _route(path)
    url = card_link(entry, value) if entry else ""
    return _external(url) if url else None


def _sibling_module(path: str) -> str:
    """还没有文档卡片的路由：同一路径前缀（如 reports/）的已归类路由过半在同一模块时取它，否则「其他」。"""
    prefix = path.removeprefix(PREFIX).split("/", 1)[0] + "/"
    routes = load(DOCS_FILE).get("routes") or {}
    counts = Counter(entry.get("module") for route, entry in routes.items() if route.startswith(prefix))
    if not counts:
        return OTHER_MODULE
    best, hits = counts.most_common(1)[0]
    return best if hits * 2 > sum(counts.values()) else OTHER_MODULE


def apply(document: dict) -> None:
    """改写 document（就地）。数据文件缺失时只加错误响应和「其他」分组。"""
    used: list[str] = []
    for path, operation in operations(document):
        entry = _route(path)
        module = entry.get("module") or _sibling_module(path)
        operation["tags"] = [module]
        used.append(module)
        url = card_link(entry) if entry else ""
        if url:
            _link(operation, url)
        _errors(operation)
        _examples(operation, entry)
    openapi_variants.apply(document, load(FIELDS_FILE), _variant_link)
    document["tags"] = _tags(list(dict.fromkeys(used)))
    document["externalDocs"] = {"url": START_PAGE, "description": "接口文档：入门"}


def _absolute(holder: dict, base: str) -> str | None:
    docs = holder.get("externalDocs")
    if not isinstance(docs, dict) or "://" in str(docs.get("url", "")):
        return None
    old = str(docs.get("url", ""))
    docs["url"] = base + old
    return old


def set_base(document: dict, base: str) -> None:
    """把相对的文档地址换成 base 开头的绝对地址（整份文档、操作的 externalDocs 和说明末行、分支的 externalDocs）。"""
    if not base:
        return
    base = base.rstrip("/") + "/"
    _absolute(document, base)
    for _, operation in operations(document):
        old = _absolute(operation, base)
        text = str(operation.get("description") or "")
        if old is not None and text.endswith(DOC_LINE + old):
            operation["description"] = text[: -len(old)] + base + old
    for schema in ((document.get("components") or {}).get("schemas") or {}).values():
        if isinstance(schema, dict):
            _absolute(schema, base)
