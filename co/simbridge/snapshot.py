"""静态元数据快照（docs/ref/_data/meta.json，由真实桥导出）：路由的请求字段、可写字段、预演模式都取自它。"""

from __future__ import annotations

import json
from functools import cache
from pathlib import Path

from co.simbridge.errors import bad

_FILE = Path(__file__).resolve().parents[2] / "docs" / "ref" / "_data" / "meta.json"
BRIDGE = "/u8co/v1/"
# API 在写路由上另带的字段，真实桥同样接受。
_API_EXTRA = frozenset(("caller_trust",))


@cache
def document() -> dict:
    return json.loads(_FILE.read_text(encoding="utf-8"))


@cache
def routes() -> dict[str, dict]:
    return {item["path"].removeprefix(BRIDGE): item for item in document()["routes"]}


@cache
def kinds() -> dict[str, dict]:
    return {item["name"]: item for item in document()["kinds"]}


def is_write(route: str) -> bool:
    return "idempotency_key" in (routes()[route]["optional"] or ())


def check_request(route: str, body: dict) -> None:
    item = routes()[route]
    allowed = {*(item["keys"] or ()), *(item["optional"] or ())}
    if is_write(route):
        allowed |= _API_EXTRA
    for key in body:
        if key not in allowed:
            raise bad(f"含未知字段 {key}", key)


def dry_mode(route: str, op: str, kind: str, source: str) -> str | None:
    if kind:
        mode = kinds()[kind]["dry_run"].get(op)
        return mode.get(source) if isinstance(mode, dict) else mode
    mode = document()["dry_run_routes"].get(route)
    return mode if isinstance(mode, str) else None


def writable(kind: str, op: str, source: str | None = None) -> dict:
    spec = kinds()[kind]["writable"][op]
    return spec[source] if source else spec


def clean_fields(values: object, spec: dict, where: str) -> dict:
    """列名转小写，不在可写名单里的拒绝。"""
    if not isinstance(values, dict):
        raise bad(f"{where} 必须是对象", where)
    out: dict = {}
    for name, value in values.items():
        key = name.lower()
        field = f"{where}.{name}"
        if key in out:
            raise bad(f"字段重复 {name}", field)
        if not _listed(key, spec):
            raise bad(f"不能设置字段 {name}", field)
        if value is None:
            raise bad(f"字段 {name} 不能为 null", field)
        out[key] = value
    return out


def _listed(key: str, spec: dict) -> bool:
    if key in spec["exact"]:
        return True
    for span in spec["spans"]:
        number = key.removeprefix(span["prefix"])
        if number != key and number.isdecimal() and not number.startswith("0"):
            return span["from"] <= int(number) <= span["to"]
    return False
