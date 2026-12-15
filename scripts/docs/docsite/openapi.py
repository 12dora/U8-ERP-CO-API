"""openapi.json 的只读视图：操作、徽章、请求体参数。"""

from __future__ import annotations

import json
from dataclasses import dataclass
from pathlib import Path

from docsite.opblock import PREFIX
from docsite.text import first_paragraph, first_sentence

ACCESS_KEY = "x-u8co-access"
DRY_RUN_KEY = "x-u8co-dry-run"
IDEM_HEADER = "idempotency-key"
# 公共参数，参数表里不重复（见 guide/conventions.md#common-params）。
COMMON = frozenset({"acc", "year", "operator", "password", "date", "dry_run"})
ACCESS_LABELS = {
    "read": "读",
    "write": "写",
    "mgmt": "管理",
    "stats": "调用统计",
    "perm_evaluate": "权限评估",
    "account_ops": "账套维护",
}


@dataclass
class Param:
    name: str
    type: str
    required: bool
    summary: str  # 说明第一段
    full: str  # 完整说明（Markdown）
    first: str  # 说明第一句


class Api:
    def __init__(self, document: dict):
        self.doc = document
        self.schemas = (document.get("components") or {}).get("schemas") or {}

    @classmethod
    def load(cls, path: Path | None) -> Api:
        if path is None or not path.exists():
            return cls({})
        return cls(json.loads(path.read_text(encoding="utf-8")))

    def operation(self, method: str, route: str) -> dict | None:
        item = (self.doc.get("paths") or {}).get(PREFIX + route) or {}
        operation = item.get(method.lower())
        return operation if isinstance(operation, dict) else None

    def routes(self) -> list[tuple[str, str]]:
        """全部（METHOD, 路由）。"""
        found = []
        for path, item in (self.doc.get("paths") or {}).items():
            if not path.startswith(PREFIX):
                continue
            for method in item:
                if method in ("get", "post"):
                    found.append((method.upper(), path[len(PREFIX):]))
        return sorted(found)

    def resolve(self, schema: dict | None) -> dict:
        seen = 0
        while isinstance(schema, dict) and "$ref" in schema and seen < 20:
            schema = self.schemas.get(schema["$ref"].rsplit("/", 1)[-1], {})
            seen += 1
        return schema or {}

    def body_schema(self, operation: dict) -> dict:
        content = ((operation.get("requestBody") or {}).get("content") or {}).get("application/json") or {}
        schema = self.resolve(content.get("schema"))
        # 按类型拆开的请求体（oneOf + discriminator，分支是 allOf[原请求体, …]）：取原请求体。
        if schema.get("discriminator") and schema.get("oneOf"):
            first = self.resolve(schema["oneOf"][0])
            return self.resolve((first.get("allOf") or [{}])[0])
        return schema

    def enum_of(self, operation: dict, name: str) -> list[str] | None:
        """请求体顶层字段的取值（enum / const，含可空）；不是枚举时 None，字段不存在时抛 KeyError。"""
        props = self.body_schema(operation).get("properties") or {}
        if name not in props:
            raise KeyError(name)
        return _enum(self.resolve(props[name]), self)

    def params(self, operation: dict, skip: set[str]) -> list[Param]:
        schema = self.body_schema(operation)
        required = set(schema.get("required") or [])
        rows = []
        for name, prop in (schema.get("properties") or {}).items():
            if name in COMMON or name in skip:
                continue
            prop = prop if "$ref" not in prop else {**self.resolve(prop), **{k: v for k, v in prop.items() if k != "$ref"}}
            text = prop.get("description") or ""
            rows.append(Param(name, self.type_text(prop), name in required, first_paragraph(text), text,
                              first_sentence(text)))
        return rows

    def type_text(self, prop: dict) -> str:
        values = _enum(prop, self)
        if values is not None:
            return "string"
        options = prop.get("anyOf") or prop.get("oneOf")
        if options:
            kinds = [self.type_text(self.resolve(item)) for item in options if item.get("type") != "null"]
            return " | ".join(dict.fromkeys(kinds)) or "null"
        kind = prop.get("type")
        if kind == "array":
            return f"array<{self.type_text(self.resolve(prop.get('items') or {}))}>"
        if isinstance(kind, list):
            return " | ".join(k for k in kind if k != "null")
        return kind or "object"


def _enum(prop: dict, api: Api) -> list[str] | None:
    if "const" in prop:
        return [str(prop["const"])]
    if "enum" in prop:
        return [str(value) for value in prop["enum"]]
    for option in prop.get("anyOf") or []:
        values = _enum(api.resolve(option), api)
        if values is not None:
            return values
    return None


def badges(operation: dict) -> dict:
    """卡片徽章所需的事实：access、dry_run、idempotent。"""
    params = operation.get("parameters") or []
    idem = any((p.get("name") or "").lower() == IDEM_HEADER and p.get("in") == "header" for p in params)
    access = operation.get(ACCESS_KEY) or ""
    return {
        "access": access,
        "dry_run": bool(operation.get(DRY_RUN_KEY)),
        "idempotent": idem or access == "write",
        "summary": operation.get("summary") or "",
    }
