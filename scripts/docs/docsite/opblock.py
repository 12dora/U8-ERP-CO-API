"""op 代码块：卡片、支持总览和覆盖测试共用的机器可读接口声明。

    ```op
    POST vouchers/create
    type: sale_order, dispatch
    action: verify, unverify
    off: partial            # 可选：partial 只有部分请求默认关闭，none 不标默认关闭
    source_type: a, b       # 可选（生单卡片）：来源类型，只用于显示和 catalog.json，不算覆盖项
    ```
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field

from docsite.text import find_fences

DISC_FIELDS = ("type", "archive", "flag")
METHODS = ("GET", "POST")
PREFIX = "/v1/co/"
ROUTE_RE = re.compile(r"^[a-z0-9_](?:[a-z0-9_/-]|\{[a-z_][a-z0-9_]*\})*$")
LINE_RE = re.compile(r"^([a-z_]+)\s*:\s*(.*)$")


@dataclass
class OpSpec:
    method: str
    route: str
    discs: dict[str, list[str]] = field(default_factory=dict)
    actions: list[str] = field(default_factory=list)
    line: int = 0
    off: str | None = None  # partial：只有部分请求默认关闭；none：不标默认关闭
    source_types: list[str] = field(default_factory=list)  # 生单来源，只显示、不算覆盖项

    @property
    def path(self) -> str:
        return PREFIX + self.route

    @property
    def values(self) -> list[str]:
        return [value for name in DISC_FIELDS for value in self.discs.get(name, [])]

    def anchors(self) -> list[str]:
        """卡片锚点：op-<路由>-<值>，没有区分值时 op-<路由>。"""
        base = "op-" + route_slug(self.route)
        return [f"{base}-{value}" for value in self.values] or [base]

    def items(self) -> list[tuple[str, str | None, str | None]]:
        """覆盖项：（路由, 字段, 值）；没有区分值时字段和值为 None。"""
        found = [(self.route, name, value) for name in DISC_FIELDS for value in self.discs.get(name, [])]
        return found or [(self.route, None, None)]


def route_slug(route: str) -> str:
    return re.sub(r"[^a-z0-9_]+", "-", route.lower()).strip("-")


def _values(raw: str) -> list[str]:
    return [item.strip() for item in raw.split(",") if item.strip()]


def _first_line(text: str) -> tuple[str, str]:
    parts = text.split()
    if len(parts) != 2 or parts[0].upper() not in METHODS:
        raise ValueError(f"第一行应为「METHOD 路由」，实际：{text!r}")
    route = parts[1].strip()
    if route.startswith(PREFIX):
        route = route[len(PREFIX):]
    if not ROUTE_RE.match(route):
        raise ValueError(f"路由不合法：{parts[1]!r}（不带 /v1/co/ 前缀，如 vouchers/create）")
    return parts[0].upper(), route


def parse_op(body: list[str], line: int = 0) -> OpSpec:
    """解析 op 块正文（不含围栏）。格式错误抛 ValueError。"""
    rows = [row.strip() for row in body if row.strip()]
    if not rows:
        raise ValueError("op 块为空")
    method, route = _first_line(rows[0])
    spec = OpSpec(method, route, line=line)
    for row in rows[1:]:
        match = LINE_RE.match(row)
        if match is None:
            raise ValueError(f"无法识别的行：{row!r}")
        key, values = match.group(1), _values(match.group(2))
        if not values:
            raise ValueError(f"{key} 没有值")
        if key in DISC_FIELDS:
            if key in spec.discs:
                raise ValueError(f"{key} 重复")
            spec.discs[key] = values
        elif key in ("action", "source_type"):
            setattr(spec, "actions" if key == "action" else "source_types", values)
        elif key == "off":
            if values not in (["partial"], ["none"]):
                raise ValueError(f"off 只收 partial 或 none，实际：{match.group(2)!r}")
            spec.off = values[0]
        else:
            raise ValueError(f"未知的键 {key}（只收 {', '.join(DISC_FIELDS)}、action、source_type、off）")
    return spec


def iter_op_blocks(text: str) -> list[tuple[int, list[str]]]:
    """Markdown 文本里的全部 op 块：（行号 1 起, 正文行）。"""
    lines = text.splitlines()
    return [(fence.start + 1, fence.body) for fence in find_fences(lines) if fence.info == "op"]
