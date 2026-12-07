"""docs/ref/_data/meta.json 与 labels.json 的宽容读取。

meta.json 是桥 meta 的静态部分（u8co-bridge.exe --dump-meta）：
  kinds[]     {name, title, family, ops{create,update,...}, sources[], writable{create, update, generate{来源: spec}}}
              spec = {head{exact[], spans[{prefix,from,to}]} | null, lines 同 | null, required{head[], lines[]},
                      lines_min, lines_max, line_control[]}
  archives[]  {name, writable[], read_only, updatable, deletable, tags_error?}
  list_kinds[]、test_only_sites[{route, kind, text}]（缺省为空；route 不带 /u8co/v1/ 前缀）
kinds / archives 也接受以名称为键的对象。缺键一律按空处理，不报错；需要的数据不存在时由调用方报错。

labels.json：{"vouchers": {类型: {"create"|"update"|"generate:<来源>": {"head"|"lines": {字段: 条目}}}},
              "archives": {档案: {字段: 条目}}}；条目是 {"label", "type"?, "max_length"?, "enum"?}（旧格式为字符串）。
"""

from __future__ import annotations

import json
import re
from dataclasses import dataclass, field
from pathlib import Path

BRIDGE_PREFIXES = ("/u8co/v1/", "u8co/v1/", "/v1/co/", "/")


@dataclass
class Kind:
    name: str
    title: str
    family: str = ""
    ops: dict = field(default_factory=dict)
    sources: list = field(default_factory=list)
    writable: dict = field(default_factory=dict)


@dataclass
class Archive:
    name: str
    writable: list | None
    read_only: bool = False
    updatable: bool = True
    deletable: bool = True


@dataclass
class Site:
    route: str
    kind: str
    text: str


def _named(value) -> list[dict]:
    if isinstance(value, dict):
        return [{"name": key, **(item if isinstance(item, dict) else {})} for key, item in value.items()]
    return [item for item in value or [] if isinstance(item, dict) and item.get("name")]


def strip_route(route: str) -> str:
    for prefix in BRIDGE_PREFIXES:
        if route.startswith(prefix):
            return route[len(prefix):]
    return route


def _site(row) -> Site | None:
    if isinstance(row, dict):
        return Site(strip_route(str(row.get("route", ""))), str(row.get("kind", "")), str(row.get("text", "")))
    if isinstance(row, (list, tuple)) and len(row) >= 2:
        return Site(strip_route(str(row[0])), str(row[1]), str(row[2]) if len(row) > 2 else "")
    return None


def _kind(item: dict) -> Kind:
    return Kind(item["name"], item.get("title") or item["name"], item.get("family") or "",
                item.get("ops") or {}, list(item.get("sources") or []), item.get("writable") or {})


def _archive(item: dict) -> Archive:
    read_only = bool(item.get("read_only"))
    return Archive(item["name"], item.get("writable"), read_only,
                   bool(item.get("updatable", not read_only)), bool(item.get("deletable", not read_only)))


class Meta:
    def __init__(self, data: dict | None = None, source: str = "docs/ref/_data/meta.json"):
        data = data or {}
        self.source = source
        self.present = bool(data)
        self.kinds = {item["name"]: _kind(item) for item in _named(data.get("kinds"))}
        self.archives = {item["name"]: _archive(item) for item in _named(data.get("archives"))}
        self.list_kinds = set(data.get("list_kinds") or [])
        self.gl = data.get("gl") if isinstance(data.get("gl"), dict) else {}
        self.gl_refs = data.get("gl_field_refs") if isinstance(data.get("gl_field_refs"), dict) else {}
        sites = [_site(row) for row in data.get("test_only_sites") or []]
        self.test_only = [site for site in sites if site is not None and site.route]

    @classmethod
    def load(cls, path: Path) -> Meta:
        if not path.exists():
            return cls({}, str(path))
        return cls(json.loads(path.read_text(encoding="utf-8")), str(path))

    def writable(self, kind: str, op: str, source: str | None = None) -> dict | None:
        item = self.kinds.get(kind)
        if item is None:
            return None
        spec = item.writable.get(op)
        if op == "generate":
            spec = (spec or {}).get(source or "")
        return spec if isinstance(spec, dict) else None

    def tier2(self, route: str, values: list[str], route_values: list[str] | None) -> list[str] | bool:
        """默认关闭的写入：返回命中的区分值；整条路由命中（kind 不是该路由的区分值）时返回 True。"""
        hits: list[str] = []
        known = set(route_values or [])
        for site in self.test_only:
            if site.route != route:
                continue
            if site.kind not in known:
                return True
            if site.kind in values and site.kind not in hits:
                hits.append(site.kind)
        return hits

    def site_texts(self, route: str, values: list[str], route_values: list[str] | None) -> list[str]:
        """与 tier2 同口径命中的登记行原文（去重，按表序）。"""
        known = set(route_values or [])
        texts = [s.text for s in self.test_only if s.route == route and (s.kind not in known or s.kind in values)]
        return list(dict.fromkeys(t for t in texts if t))

    def op_flag(self, kind: str, op: str) -> bool | None:
        """单据类型是否支持某操作；load 恒为真，list 看 list_kinds。类型不在 meta 里时 None。"""
        item = self.kinds.get(kind)
        if op == "list":
            return kind in self.list_kinds if self.list_kinds else None
        if item is None:
            return None
        if op == "load":
            return True
        return bool(item.ops.get(op))


CJK_GAP_RE = re.compile(r"(?<=[\u3400-\u9fff])\s+(?=[\u3400-\u9fff])")


def _entry(value) -> dict:
    if isinstance(value, str):
        value = {"label": value}
    if not isinstance(value, dict):
        return {}
    label = value.get("label")
    if isinstance(label, str):
        # U8 标准标题里有用空格对齐的（如「备    注」）。
        value = {**value, "label": CJK_GAP_RE.sub("", label.strip())}
    return value


def _find(table: dict, name: str) -> dict:
    if not isinstance(table, dict):
        return {}
    if name in table:
        return _entry(table[name])
    lower = name.lower()
    for key, value in table.items():
        if key.lower() == lower:
            return _entry(value)
    return {}


class Labels:
    def __init__(self, data: dict | None = None):
        data = data or {}
        self.vouchers = data.get("vouchers") or {}
        self.archive_labels = data.get("archives") or {}

    @classmethod
    def load(cls, path: Path) -> Labels:
        if not path.exists():
            return cls({})
        return cls(json.loads(path.read_text(encoding="utf-8")))

    def voucher(self, kind: str, op_key: str, side: str, name: str) -> dict:
        """字段条目；本操作没有时依次取同类型 create、其他操作的同名字段；都没有时为空（名称留空，不报错）。"""
        ops = self.vouchers.get(kind) or {}
        for key in [op_key, "create"] + sorted(ops):
            found = _find((ops.get(key) or {}).get(side) or {}, name)
            if found:
                return found
        return {}

    def archive(self, kind: str, name: str) -> dict:
        return _find(self.archive_labels.get(kind) or {}, name)
