"""JSON 示例的排版：能解析且紧凑形式超过 80 字符时按 2 空格缩进展开，60 字符以内的子对象、子数组留在一行。

解析不了的（如带裸 … 占位）原样保留。
"""

from __future__ import annotations

import json

WIDE = 80
LEAF = 60
INDENT = "  "


def _compact(value) -> str:
    return json.dumps(value, ensure_ascii=False, separators=(", ", ": "))


def _format(value, depth: int) -> str:
    compact = _compact(value)
    if len(compact) <= LEAF or not isinstance(value, (dict, list)) or not value:
        return compact
    pad = INDENT * (depth + 1)
    if isinstance(value, dict):
        items = [f"{pad}{json.dumps(k, ensure_ascii=False)}: {_format(v, depth + 1)}" for k, v in value.items()]
        return "{\n" + ",\n".join(items) + "\n" + INDENT * depth + "}"
    items = [pad + _format(v, depth + 1) for v in value]
    return "[\n" + ",\n".join(items) + "\n" + INDENT * depth + "]"


def pretty(code: str) -> str:
    """排好的 JSON 文本；不需要或不能排时返回原文。"""
    try:
        value = json.loads(code)
    except ValueError:
        return code
    if len(_compact(value)) <= WIDE:
        return code
    return _format(value, 0)


def is_json(info: str) -> bool:
    parts = info.split(None, 1)
    return bool(parts) and parts[0].lower() == "json"
