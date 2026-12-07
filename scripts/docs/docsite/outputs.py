"""站点根目录的机器可读文件：catalog.json、search-index.json、llms.txt、sitemap.xml、robots.txt。"""

from __future__ import annotations

import html
import json
from dataclasses import dataclass, field

from docsite.cards import Card
from docsite.fields import FieldTable
from docsite.pages import Nav, Page


@dataclass
class PageOut:
    page: Page
    h2: list[tuple[str, str]] = field(default_factory=list)
    section_keys: dict[int, set[str]] = field(default_factory=dict)
    cards: list[Card] = field(default_factory=list)
    summary: str = ""


def dumps(data) -> str:
    return json.dumps(data, ensure_ascii=False, sort_keys=True, indent=1) + "\n"


def _fields(tables: list[FieldTable], side: str) -> list[dict]:
    return [{"name": r.name, "label": r.label, "required": r.required}
            for t in tables if t.side == side for r in t.rows]


def _by_side(tables: list[FieldTable]) -> dict:
    return {side: _fields(tables, side) for side in ("head", "lines", "archive", "cash_flow") if _fields(tables, side)}


def _groups(tables: list[FieldTable]) -> dict[tuple[str, str], list[FieldTable]]:
    """按 fields 标记的（类型, 来源）分组，保持出现顺序；没有类型的表（档案、总账）不分组。"""
    groups: dict[tuple[str, str], list[FieldTable]] = {}
    for table in tables:
        groups.setdefault((table.kind, table.source), []).append(table)
    return groups


def _variant(kind: str, source: str, tables: list[FieldTable]) -> dict:
    item = {"type": kind, "fields": _by_side(tables)}
    if source:
        item["source_type"] = source
    return item


def card_entry(card: Card, url: str) -> dict:
    entry = {
        "route": card.spec.route,
        "path": card.spec.path,
        "method": card.spec.method,
        "discriminators": {k: list(v) for k, v in card.spec.discs.items()},
        "access": card.access,
        "dry_run": card.dry_run,
        "idempotency_key": card.idempotent,
        "default_off": "partial" if card.partial else (
            card.tier2 if isinstance(card.tier2, bool) else (sorted(card.tier2) or False)),
        "url": f"{url}#{card.anchor}",
        "purpose": card.purpose,
    }
    if card.spec.actions:
        entry["actions"] = list(card.spec.actions)
    if card.off_texts:
        entry["default_off_notes"] = list(card.off_texts)
    if card.sources:
        entry["source_type"] = list(card.sources)
    if card.fields:
        groups = _groups(card.fields)
        if len(groups) > 1:
            entry["fields_variants"] = [_variant(kind, source, tables) for (kind, source), tables in groups.items()]
        else:
            entry["fields"] = _by_side(card.fields)
    if card.params is not None:
        entry["params"] = [{"name": p.name, "type": p.type, "required": p.required, "description": p.first}
                           for p in card.params]
    return entry


def catalog(outs: list[PageOut]) -> str:
    entries = [card_entry(card, out.page.html_path) for out in outs for card in out.cards]
    entries.sort(key=lambda e: (e["route"], e["method"], e["url"]))
    return dumps({"version": 1, "operations": entries})


def search_index(outs: list[PageOut]) -> str:
    pages = []
    for out in outs:
        sections = []
        for i, (anchor, title) in enumerate(out.h2):
            keys = sorted(out.section_keys.get(i, set()))
            sections.append({"id": anchor, "title": title, "keys": " ".join(keys)})
        pages.append({
            "url": out.page.html_path,
            "title": out.page.title,
            "summary": out.summary,
            "keys": " ".join(sorted(out.section_keys.get(-1, set()))),
            "sections": sections,
        })
    return json.dumps({"pages": pages}, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n"


def llms(nav: Nav, outs: dict[str, PageOut], base: str, intro: str) -> str:
    """llms.txt：按 nav 分组，每页一行「[标题](Markdown 地址): 摘要」。"""
    lines = [f"# {nav.site}", "", f"> {intro}", ""]

    def row(page: Page) -> str:
        out = outs.get(page.path)
        summary = out.summary if out else page.summary
        return f"- [{page.title}]({base}{page.path})" + (f": {summary}" if summary else "")

    for section in nav.sections:
        pages = [p for p in nav.pages if p.section == section["title"] and p.group is None]
        if pages:
            lines += [f"## {section['title']}", ""] + [row(p) for p in pages] + [""]
        for group in section.get("groups", []):
            pages = [p for p in nav.pages if p.section == section["title"] and p.group == group["title"]]
            lines += [f"## {section['title']} · {group['title']}", ""] + [row(p) for p in pages] + [""]
    lines += [
        "## 机器可读",
        "",
        f"- [catalog.json]({base}catalog.json): 每个接口卡片一条：路由、区分值、权限、预演、默认关闭、字段与参数",
        f"- [openapi.json]({base}openapi.json): OpenAPI 3.1 接口描述（离线导出）",
        "",
    ]
    return "\n".join(lines)


def sitemap(base: str | None, paths: list[str]) -> str | None:
    if not base:
        return None
    urls = "".join(f"  <url><loc>{html.escape(base + path)}</loc></url>\n" for path in paths)
    return (
        '<?xml version="1.0" encoding="UTF-8"?>\n'
        '<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n'
        f"{urls}</urlset>\n"
    )


def robots(base: str | None) -> str:
    text = "User-agent: *\nAllow: /\n"
    if base:
        text += f"Sitemap: {base}sitemap.xml\n"
    return text
