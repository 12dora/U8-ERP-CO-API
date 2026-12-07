"""文档覆盖：每个接口都有接口卡片（docs/ref、docs/guide 里的 op 块），卡片不写不存在的路由或取值，nav.json 与磁盘一致。

期望集合来自代码：路由表（POST_ROUTES 与 GET 路由）。按单据类型、档案、票据方向分派的路由（PER_VALUE_ROUTES）
要求每个取值（请求模型里 Literal 字段的每个值）都有卡片；其他路由只要求至少一张卡片。
op 块的解析与站点生成器共用 scripts/docs/docsite/opblock.py。
"""

from __future__ import annotations

import importlib
import json
import sys
import types
import typing
from collections import defaultdict
from pathlib import Path

from u8co_api import co_routes

ROOT = Path(__file__).resolve().parents[2]
DOCS = ROOT / "docs"
PREFIX = "/v1/co/"
DISC_FIELDS = ("type", "archive", "flag")


def _opblock():
    """站点生成器的 op 块解析（scripts/docs/docsite/opblock.py，只用标准库）。"""
    path = str(ROOT / "scripts" / "docs")
    if path not in sys.path:
        sys.path.insert(0, path)
    return importlib.import_module("docsite.opblock")

# 按取值展开的路由 → 区分字段。这些路由的每个取值是一种单据、档案或票据方向，各自要有卡片；
# 以 / 结尾的是前缀（workflow/*、notes/*）；按顺序取第一条匹配，所以具体路由（notes/get）写在前缀之前。其余路由（查询、批量读取、报表、应收应付、总账等）有一张卡片即可。
# 路由的请求模型没有该字段时按整条路由要求。
PER_VALUE_ROUTES = (
    ("vouchers/load", "type"),
    ("vouchers/list", "type"),
    ("vouchers/create", "type"),
    ("vouchers/update", "type"),
    ("vouchers/delete", "type"),
    ("vouchers/verify", "type"),
    ("vouchers/close", "type"),
    ("vouchers/generate", "type"),
    ("vouchers/change", "type"),
    ("vouchers/lock", "type"),
    ("archives/get", "archive"),
    ("archives/list", "archive"),
    ("archives/create", "archive"),
    ("archives/update", "archive"),
    ("archives/delete", "archive"),
    ("vouchers/position_clear", "type"),
    ("intercompany/generate_buyer", "type"),
    ("workflow/", "type"),
    ("notes/get", "type"),
    ("notes/", "flag"),
)

# 例外：（路由, 字段, 值）→ 原因。只用于代码里有、但不该有卡片的项。目前没有。
ALLOWED_MISSING: dict[tuple[str, str | None, str | None], str] = {
    ("intercompany/generate_buyer", "type", "other_in"): "请求模型收 other_in，但接口拒绝（400），不写卡片",
}


def _literal_values(annotation) -> list[str] | None:
    """Literal[...]、Optional[Literal[...]]、Annotated[Literal[...], ...] 的取值；不是 Literal 时 None。"""
    origin = typing.get_origin(annotation)
    if origin is typing.Literal:
        return [str(value) for value in typing.get_args(annotation)]
    if origin is typing.Annotated:
        return _literal_values(typing.get_args(annotation)[0])
    if origin in (typing.Union, types.UnionType):
        found: list[str] = []
        for arg in typing.get_args(annotation):
            found += _literal_values(arg) or []
        return found or None
    return None


def _model_fields(model) -> dict[str, list[str] | None]:
    """模型里 type、archive、flag 字段 → Literal 取值（不是 Literal 时 None）。"""
    fields = getattr(model, "model_fields", {}) or {}
    return {name: _literal_values(fields[name].annotation) for name in DISC_FIELDS if name in fields}


def _per_value_field(route: str) -> str | None:
    for key, name in PER_VALUE_ROUTES:
        if route == key or (key.endswith("/") and route.startswith(key)):
            return name
    return None


def api_routes() -> dict[tuple[str, str], dict[str, list[str] | None]]:
    """（METHOD, 路由）→ 区分字段的取值。"""
    found = {("POST", r.path[len(PREFIX):]): _model_fields(r.body_model) for r in co_routes.POST_ROUTES}
    for route in co_routes._co_router().routes:
        path = getattr(route, "path", "")
        if path.startswith(PREFIX) and "GET" in (getattr(route, "methods", None) or ()):
            found.setdefault(("GET", path[len(PREFIX):]), {})
    return found


def expected_items(routes) -> dict[tuple[str, str], set]:
    """（METHOD, 路由）→ 期望的覆盖项：{(字段, 值)}；只要求整条路由时为 {(None, None)}。"""
    expected = {}
    for key, fields in routes.items():
        name = _per_value_field(key[1])
        values = fields.get(name) if name else None
        expected[key] = {(name, value) for value in values} if values else {(None, None)}
    return expected


def doc_cards() -> list[tuple[str, int, object]]:
    """nav.json 列出的、在磁盘上的页面里的全部 op 块（站点只发布这些页面）。"""
    opblock = _opblock()
    found = []
    for item in _nav_pages():
        path = DOCS / item["path"]
        if item.get("generated") or not path.exists():
            continue
        text = path.read_text(encoding="utf-8")
        for line, body in opblock.iter_op_blocks(text):
            found.append((f"docs/{item['path']}", line, opblock.parse_op(body, line)))
    return found


def _group(problems: dict[str, list[str]]) -> str:
    return "\n".join(f"{route}:\n  " + "\n  ".join(sorted(items)) for route, items in sorted(problems.items()))


def test_every_interface_has_a_card():
    routes = api_routes()
    covered: dict[tuple[str, str], set] = defaultdict(set)
    for _, _, spec in doc_cards():
        covered[(spec.method, spec.route)].add((None, None))
        for name in DISC_FIELDS:
            for value in spec.discs.get(name, []):
                covered[(spec.method, spec.route)].add((name, value))
    missing: dict[str, list[str]] = defaultdict(list)
    for key, items in expected_items(routes).items():
        for name, value in items - covered.get(key, set()):
            if (key[1], name, value) in ALLOWED_MISSING:
                continue
            missing[f"{key[0]} {key[1]}"].append(f"{name}={value}" if name else "（整条路由）")
    assert not missing, "下列接口没有接口卡片（按路由分组）：\n" + _group(missing)


def test_cards_name_existing_routes_and_values():
    routes = api_routes()
    bad: dict[str, list[str]] = defaultdict(list)
    for where, line, spec in doc_cards():
        key = (spec.method, spec.route)
        if key not in routes:
            bad[f"{spec.method} {spec.route}"].append(f"{where}:{line} 路由不存在")
            continue
        for name, values in spec.discs.items():
            if name not in routes[key]:
                bad[f"{spec.method} {spec.route}"].append(f"{where}:{line} 请求模型没有字段 {name}")
                continue
            allowed = routes[key][name]
            for value in values:
                if allowed is not None and value not in allowed:
                    bad[f"{spec.method} {spec.route}"].append(f"{where}:{line} {name}={value} 不是合法取值")
    assert not bad, "接口卡片写了不存在的路由或取值：\n" + _group(bad)


def _nav_pages() -> list[dict]:
    data = json.loads((DOCS / "nav.json").read_text(encoding="utf-8"))
    pages = []
    for section in data.get("sections", []):
        pages += section.get("pages", [])
        for group in section.get("groups", []):
            pages += group.get("pages", [])
    return pages


def test_nav_matches_disk():
    pages = _nav_pages()
    listed = {page["path"] for page in pages}
    missing = sorted(page["path"] for page in pages if not page.get("generated") and not (DOCS / page["path"]).exists())
    unlisted = sorted(
        path.relative_to(DOCS).as_posix()
        for folder in ("ref", "guide")
        for path in (DOCS / folder).rglob("*.md")
        if "_data" not in path.relative_to(DOCS).parts and path.relative_to(DOCS).as_posix() not in listed
    )
    problems = [f"nav.json 列出但不存在：docs/{p}" for p in missing]
    problems += [f"docs/ref、docs/guide 下的页面不在 nav.json：docs/{p}" for p in unlisted]
    assert not problems, "\n".join(problems)


def test_shared_constants():
    opblock = _opblock()
    assert (opblock.PREFIX, opblock.DISC_FIELDS) == (PREFIX, DISC_FIELDS)


def test_literal_helper():
    assert _literal_values(typing.Literal["a", "b"]) == ["a", "b"]
    assert _literal_values(typing.Optional[typing.Literal["a"]]) == ["a"]
    assert _literal_values(typing.Literal["a"] | None) == ["a"]
    assert _literal_values(str) is None
    assert _per_value_field("workflow/approve") == "type"
    assert _per_value_field("vouchers/search") is None
    assert _per_value_field("notes/get") == "type"
    assert _per_value_field("notes/create") == "flag"
