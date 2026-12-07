"""接口卡片：op 块 + openapi.json + meta.json → 请求行、区分值、徽章。"""

from __future__ import annotations

import html
from dataclasses import dataclass, field

from docsite.fields import FieldTable
from docsite.meta import Meta
from docsite.opblock import DISC_FIELDS, OpSpec, route_slug
from docsite.openapi import ACCESS_LABELS, Api, Param, badges

ENABLE_WRITES = "guide/writes.md#enable-writes"


@dataclass
class Card:
    spec: OpSpec
    page: str  # docs/ 下的页面路径
    section: int  # 所在 ## 小节的序号（0 起；-1 表示在第一个 ## 之前）
    purpose: str
    access: str
    dry_run: bool
    idempotent: bool
    summary: str
    tier2: list[str] | bool
    fields: list[FieldTable] = field(default_factory=list)
    params: list[Param] | None = None
    ids: list[str] = field(default_factory=list)  # 本页唯一的锚点，与 spec.anchors() 一一对应
    off_texts: list[str] = field(default_factory=list)  # 命中的默认关闭登记原文（徽章 title）
    sources: list[str] = field(default_factory=list)  # 生单来源类型：op 块的 source_type 行，加 fields generate 标记的来源

    @property
    def partial(self) -> bool:
        return self.spec.off == "partial"

    @property
    def anchor(self) -> str:
        return self.anchor_ids()[0]

    def anchor_ids(self) -> list[str]:
        return self.ids or self.spec.anchors()

    def anchor_for(self, value: str | None) -> str:
        """该区分值的锚点；没有时取第一个。"""
        base = self.spec.anchors()
        ids = self.anchor_ids()
        for i, item in enumerate(base):
            if value is not None and item == f"op-{route_slug(self.spec.route)}-{value}":
                return ids[i]
        return ids[0]


def unique_ids(anchors: list[str], used: set[str]) -> list[str]:
    """同一页里重复的锚点按出现顺序加 -2、-3。"""
    out = []
    for anchor in anchors:
        candidate, n = anchor, 2
        while candidate in used:
            candidate, n = f"{anchor}-{n}", n + 1
        used.add(candidate)
        out.append(candidate)
    return out


def _check_values(spec: OpSpec, api: Api, operation: dict) -> None:
    for name, values in spec.discs.items():
        try:
            allowed = api.enum_of(operation, name)
        except KeyError:
            raise ValueError(f"{spec.route} 的请求体没有字段 {name}") from None
        bad = [value for value in values if allowed is not None and value not in allowed]
        if bad:
            raise ValueError(f"{spec.route} 的 {name} 不收 {', '.join(bad)}")


def _route_values(api: Api, operation: dict) -> list[str]:
    """路由全部区分字段（type、archive、flag）的取值，不论卡片写了哪些：
    登记行的 kind 是其中之一时只管该值，否则管整条路由。"""
    found: list[str] = []
    for name in DISC_FIELDS:
        try:
            found += api.enum_of(operation, name) or []
        except KeyError:
            continue
    return found


def build_card(spec: OpSpec, api: Api, meta: Meta, where: tuple[str, int, str]) -> Card:
    """where = (页面, 小节序号, 用途句)。路由不存在或区分值不合法时抛 ValueError。"""
    operation = api.operation(spec.method, spec.route)
    if operation is None:
        raise ValueError(f"openapi.json 里没有 {spec.method} {spec.path}")
    _check_values(spec, api, operation)
    route_values = _route_values(api, operation)
    facts = badges(operation)
    tier2 = [] if spec.off == "none" else meta.tier2(spec.route, spec.values, route_values)
    page, section, purpose = where
    card = Card(spec, page, section, purpose, facts["access"], facts["dry_run"], facts["idempotent"],
                facts["summary"], tier2)
    card.sources = list(spec.source_types)
    if spec.off != "none":
        card.off_texts = meta.site_texts(spec.route, spec.values, route_values)
    return card


def _e(text: str) -> str:
    return html.escape(text, quote=True)


def badge_list(card: Card) -> list[tuple[str, str]]:
    """（样式, 文字）。"""
    found = []
    if card.access:
        found.append((f"access-{card.access}", ACCESS_LABELS.get(card.access, card.access)))
    if card.dry_run:
        found.append(("dry-run", "支持预演"))
    if card.idempotent:
        found.append(("idem", "幂等键"))
    if card.partial:
        found.append(("tier2", "部分默认关闭"))
    elif card.tier2:
        label = "默认关闭"
        if isinstance(card.tier2, list) and set(card.tier2) != set(card.spec.values):
            label += "（" + "、".join(card.tier2) + "）"
        found.append(("tier2", label))
    return found


def card_html(card: Card, enable_href: str) -> str:
    spec = card.spec
    anchors = card.anchor_ids()
    extra = "".join(f'<span class="op-anchor" id="{_e(a)}"></span>' for a in anchors[1:])
    chips = "".join(
        f'<span class="chip"><span class="chip-key">{_e(name)}</span>{_e(value)}</span>'
        for name in DISC_FIELDS for value in spec.discs.get(name, [])
    )
    chips += "".join(f'<span class="chip"><span class="chip-key">source_type</span>{_e(s)}</span>' for s in card.sources)
    if spec.actions:
        chips += "".join(f'<span class="chip chip-action"><span class="chip-key">action</span>{_e(a)}</span>'
                         for a in spec.actions)
    marks = []
    for css, text in badge_list(card):
        if css == "tier2":
            title = f' title="{_e("；".join(card.off_texts))}"' if card.off_texts else ""
            marks.append(f'<a class="badge badge-{_e(css)}" href="{_e(enable_href)}"{title}>{_e(text)}</a>')
        else:
            marks.append(f'<span class="badge badge-{_e(css)}">{_e(text)}</span>')
    method = spec.method.lower()
    return (
        f'<div class="op-card" id="{_e(anchors[0])}" data-route="{_e(spec.route)}">{extra}'
        f'<div class="op-line"><span class="method method-{method}">{spec.method}</span>'
        f'<code class="op-path">{_e(spec.path)}</code>'
        f'<button class="copy" type="button" data-copy="{_e(spec.path)}" aria-label="复制路径">复制</button></div>'
        + (f'<div class="op-chips">{chips}</div>' if chips else "")
        + (f'<div class="op-badges">{"".join(marks)}</div>' if marks else "")
        + "</div>"
    )


def card_md(card: Card, body: list[str], enable_href: str) -> str:
    """Markdown 原文里的卡片：保留 op 块，再加一行请求行和徽章。"""
    spec = card.spec
    line = f"`{spec.method} {spec.path}`"
    for name in DISC_FIELDS:
        if spec.discs.get(name):
            line += f" {name}=" + ",".join(spec.discs[name])
    if card.sources:
        line += " source_type=" + ",".join(card.sources)
    labels = [text for _, text in badge_list(card)]
    if labels:
        line += " · " + " · ".join(labels)
    if card.tier2 or card.partial:
        line += f"（[开启方法]({enable_href})）"
    # 矩阵、目录里的 #op-… 链接在 Markdown 副本里也要能落到卡片：锚点写在 op 块之前。
    anchors = "".join(f'<a id="{_e(a)}"></a>' for a in card.anchor_ids())
    return anchors + "\n\n```op\n" + "\n".join(body) + "\n```\n\n" + line + "\n"
