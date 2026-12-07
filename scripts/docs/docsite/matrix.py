"""支持总览（guide/matrix.md）：单据类型 × 操作、档案 × 操作、报表清单。产出 Markdown，再走普通页面的渲染。"""

from __future__ import annotations

import posixpath

from docsite.cards import Card
from docsite.meta import Meta
from docsite.pages import Nav
from docsite.text import md_cell

PAGE = "guide/matrix.md"
VOUCHER_OPS = (
    ("读取", "load"), ("列表", "list"), ("新增", "create"), ("修改", "update"),
    ("删除", "delete"), ("审核", "verify"), ("关闭", "close"), ("生单", "generate"),
)
ARCHIVE_OPS = (("读取", "get"), ("列表", "list"), ("新增", "create"), ("修改", "update"), ("删除", "delete"))
OTHER = "其他"


def card_index(cards: list[Card]) -> dict[tuple, Card]:
    found: dict[tuple, Card] = {}
    for card in cards:
        for item in card.spec.items():
            found.setdefault(item, card)
    return found


def _link(target_page: str, anchor: str = "", source: str = PAGE) -> str:
    rel = posixpath.relpath(target_page, posixpath.dirname(source))
    return rel + ("#" + anchor if anchor else "")


def _owners(nav: Nav, key: str) -> dict[str, tuple[str, str]]:
    """类型（或档案）→（页面路径, 模块标题）。key 是 types 或 archives。"""
    found: dict[str, tuple[str, str]] = {}
    for page in nav.pages:
        for name in getattr(page, key):
            found.setdefault(name, (page.path, page.group or page.section))
    return found


def _tier2(meta: Meta, card: Card | None, route: str, value: str) -> str:
    """单元格后缀：「 默认关闭」「 部分默认关闭」或空。"""
    if card is not None:
        if card.partial:
            return " 部分默认关闭"
        hit = card.tier2 is True or (isinstance(card.tier2, list) and value in card.tier2)
        return " 默认关闭" if hit else ""
    hit = any(site.route == route and site.kind == value for site in meta.test_only)
    return " 默认关闭" if hit else ""


def _cell(found: tuple[Card, str] | None, flag: bool | None, tier2: str) -> str:
    if found is not None:
        text = f"[✓]({_link(found[0].page, found[1])})"
    elif flag:
        text = "✓"
    else:
        return "—"
    return text + tier2


def _card_for(index: dict, route: str, field: str, value: str) -> tuple[Card, str] | None:
    """（第一张卡片, 该值的锚点）。"""
    card = index.get((route, field, value))
    return None if card is None else (card, card.anchor_for(value))


def _ordered(names: list[str], owners: dict[str, tuple[str, str]], nav: Nav) -> list[tuple[str, list[str]]]:
    order = {page.path: i for i, page in enumerate(nav.pages)}
    groups: dict[str, list[str]] = {}
    for name in sorted(names, key=lambda n: (order.get(owners.get(n, ("", ""))[0], 10**6), n)):
        groups.setdefault(owners.get(name, ("", OTHER))[1], []).append(name)
    return list(groups.items())


def _voucher_rows(meta: Meta, nav: Nav, index: dict) -> list[str]:
    owners = _owners(nav, "types")
    names = sorted(set(meta.kinds) | set(owners))
    out = []
    for group, kinds in _ordered(names, owners, nav):
        out += [f"### {group}", "", "| 单据 | " + " | ".join(t for t, _ in VOUCHER_OPS) + " |",
                "|---|" + "---|" * len(VOUCHER_OPS)]
        for kind in kinds:
            title = meta.kinds[kind].title if kind in meta.kinds else kind
            label = f"{md_cell(title)} `{kind}`"
            if kind in owners:
                label = f"[{md_cell(title)}]({_link(owners[kind][0])}) `{kind}`"
            cells = []
            for _, op in VOUCHER_OPS:
                route = f"vouchers/{op}"
                found = _card_for(index, route, "type", kind)
                card = found[0] if found else None
                cells.append(_cell(found, meta.op_flag(kind, op), _tier2(meta, card, route, kind)))
            out.append(f"| {label} | " + " | ".join(cells) + " |")
        out.append("")
    return out


def _archive_flag(meta: Meta, name: str, op: str) -> bool | None:
    item = meta.archives.get(name)
    if item is None:
        return None
    return {"get": True, "list": True, "create": not item.read_only, "update": item.updatable,
            "delete": item.deletable}[op]


def _archive_rows(meta: Meta, nav: Nav, index: dict) -> list[str]:
    owners = _owners(nav, "archives")
    names = sorted(set(meta.archives) | set(owners))
    if not names:
        return []
    out = ["| 档案 | " + " | ".join(t for t, _ in ARCHIVE_OPS) + " |", "|---|" + "---|" * len(ARCHIVE_OPS)]
    for name in names:
        label = f"[`{name}`]({_link(owners[name][0])})" if name in owners else f"`{name}`"
        cells = []
        for _, op in ARCHIVE_OPS:
            route = f"archives/{op}"
            found = _card_for(index, route, "archive", name)
            card = found[0] if found else None
            cells.append(_cell(found, _archive_flag(meta, name, op), _tier2(meta, card, route, name)))
        out.append(f"| {label} | " + " | ".join(cells) + " |")
    return out + [""]


def _report_rows(cards: list[Card], nav: Nav) -> list[str]:
    order = {page.path: i for i, page in enumerate(nav.pages)}
    titles = {page.path: page.title for page in nav.pages}
    seen: set[str] = set()
    rows = []
    for card in sorted(cards, key=lambda c: (order.get(c.page, 10**6), c.spec.route)):
        route = card.spec.route
        if not route.startswith("reports/") or route in seen:
            continue
        seen.add(route)
        link = f"[{md_cell(titles.get(card.page, card.page))}]({_link(card.page, card.anchor)})"
        rows.append(f"| {md_cell(card.summary or route)} | `{route}` | {link} |")
    if not rows:
        return []
    return ["| 报表 | 路由 | 页面 |", "|---|---|---|"] + rows + [""]


def build_matrix(meta: Meta, nav: Nav, cards: list[Card]) -> str:
    index = card_index(cards)
    out = [
        "✓ 有接口卡片（点击跳到卡片）；— 不支持；「默认关闭」的写入要先打开开关，「部分默认关闭」指只有部分请求如此，"
        f"见[默认关闭的写入]({_link('guide/writes.md', 'enable-writes')})。",
        "",
        "## 单据 {#vouchers}",
        "",
    ]
    out += _voucher_rows(meta, nav, index)
    archives = _archive_rows(meta, nav, index)
    if archives:
        out += ["## 基础档案 {#archives}", ""] + archives
    reports = _report_rows(cards, nav)
    if reports:
        out += ["## 报表 {#reports}", ""] + reports
    return "\n".join(out).rstrip() + "\n"
