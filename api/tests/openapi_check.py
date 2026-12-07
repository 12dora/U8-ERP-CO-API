"""测试用的小型 JSON Schema 校验：只覆盖按类型请求体用到的关键字（不引入 jsonschema 依赖）。

支持 $ref（#/components/schemas/）、allOf、oneOf、not、const、enum、type、required、properties、
patternProperties、additionalProperties: false、items、minItems、maxItems、maxProperties、maxLength。
标准关键字按 JSON Schema 区分大小写；变体的 x-u8co-closed（只收列出的键）与 x-u8co-required（必填键）
按服务的口径不区分大小写比对，所以名单外的字段仍会查出来。返回问题列表（空表示通过）。
"""

from __future__ import annotations

import re

REF = "#/components/schemas/"
CLOSED = "x-u8co-closed"  # 只收列出的键（键名不区分大小写），见 u8co_api.openapi_variants
REQUIRED = "x-u8co-required"  # 必填键（不区分大小写）
_TYPES = {
    "string": lambda v: isinstance(v, str),
    "number": lambda v: isinstance(v, (int, float)) and not isinstance(v, bool),
    "integer": lambda v: isinstance(v, int) and not isinstance(v, bool),
    "boolean": lambda v: isinstance(v, bool),
    "object": lambda v: isinstance(v, dict),
    "array": lambda v: isinstance(v, list),
    "null": lambda v: v is None,
}


def validate(value: object, schema: dict, schemas: dict, at: str = "$") -> list[str]:
    if "$ref" in schema:
        return validate(value, schemas[schema["$ref"].removeprefix(REF)], schemas, at)
    problems: list[str] = []
    for part in schema.get("allOf") or []:
        problems += validate(value, part, schemas, at)
    if "oneOf" in schema:
        hits = [validate(value, part, schemas, at) for part in schema["oneOf"]]
        passed = [h for h in hits if not h]
        if len(passed) != 1:
            near = [h for h in hits if not any(_disc_miss(p, at) for p in h)] or hits
            best = min(near, key=len) if near else []
            problems.append(f"{at}: oneOf 命中 {len(passed)} 个分支" + (f"；最近的分支：{best[:3]}" if best else ""))
    if isinstance(schema.get("not"), dict) and not validate(value, schema["not"], schemas, at):
        problems.append(f"{at}: 不应满足 not 分支")
    problems += _scalar(value, schema, at)
    if isinstance(value, dict):
        problems += _object(value, schema, schemas, at)
    if isinstance(value, list):
        problems += _array(value, schema, schemas, at)
    return problems


def _scalar(value: object, schema: dict, at: str) -> list[str]:
    problems = []
    if "const" in schema and value != schema["const"]:
        problems.append(f"{at}: 应为 {schema['const']!r}")
    if "enum" in schema and value not in schema["enum"]:
        problems.append(f"{at}: {value!r} 不在取值内")
    kinds = schema.get("type")
    if kinds is not None:
        kinds = [kinds] if isinstance(kinds, str) else kinds
        if not any(_TYPES[k](value) for k in kinds):
            problems.append(f"{at}: 类型应为 {kinds}，实际 {type(value).__name__}")
    if isinstance(value, str) and "maxLength" in schema and len(value) > schema["maxLength"]:
        problems.append(f"{at}: 超过 {schema['maxLength']} 个字符")
    return problems


def _object(value: dict, schema: dict, schemas: dict, at: str) -> list[str]:
    """标准关键字按 JSON Schema 区分大小写；x-u8co-closed / x-u8co-required 按服务的口径不区分大小写。"""
    problems = [f"{at}: 缺 {name}" for name in schema.get("required") or [] if name not in value]
    if "maxProperties" in schema and len(value) > schema["maxProperties"]:
        problems.append(f"{at}: 最多 {schema['maxProperties']} 个键")
    lower = {str(k).lower(): v for k, v in value.items()}
    problems += [f"{at}: 缺 {name}" for name in schema.get(REQUIRED) or [] if name.lower() not in lower]
    props = schema.get("properties") or {}
    folded = {name.lower(): item for name, item in props.items()}
    patterns = schema.get("patternProperties") or {}
    closed = schema.get(CLOSED) is True
    for key, item in value.items():
        prop = props.get(key) if key in props else (folded.get(str(key).lower()) if closed else None)
        if prop is not None:
            problems += validate(item, prop, schemas, f"{at}.{key}")
            continue
        flags = re.IGNORECASE if closed else 0
        if any(re.search(p, str(key), flags) for p in patterns):
            continue
        if closed or schema.get("additionalProperties") is False:
            problems.append(f"{at}: 不收 {key}")
    return problems


def _array(value: list, schema: dict, schemas: dict, at: str) -> list[str]:
    problems = []
    if len(value) < schema.get("minItems", 0):
        problems.append(f"{at}: 至少 {schema['minItems']} 项")
    if "maxItems" in schema and len(value) > schema["maxItems"]:
        problems.append(f"{at}: 最多 {schema['maxItems']} 项")
    items = schema.get("items")
    if isinstance(items, dict):
        for i, item in enumerate(value):
            problems += validate(item, items, schemas, f"{at}[{i}]")
    return problems


def _disc_miss(problem: str, at: str) -> bool:
    """分支的区分字段（直接子键）与示例不符。"""
    head, _, message = problem.partition(": ")
    child = head.startswith(at + ".") and "." not in head[len(at) + 1:]
    return child and (message.startswith("应为") or message.endswith("不在取值内"))
