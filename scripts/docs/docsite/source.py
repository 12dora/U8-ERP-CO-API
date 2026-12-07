"""页面正文转换：op 块 → 卡片，生成器标记 → 表格，围栏代码块 → 带复制按钮的代码块。

产出两份文本：送给 Markdown 渲染的（卡片、表格、代码块换成占位符，HTML 存在 stash 里），
和发布为 .md 原文的（标记展开成 Markdown 表格，op 块保留并加一行请求行）。
"""

from __future__ import annotations

import html
import re
from dataclasses import dataclass, field

from docsite.cards import ENABLE_WRITES, Card, build_card, card_html, card_md, unique_ids
from docsite.fields import (
    archive_table,
    fields_html,
    fields_md,
    gl_tables,
    params_html,
    params_md,
    voucher_tables,
)
from docsite.jsonfmt import is_json, pretty
from docsite.opblock import parse_op
from docsite.pages import Page
from docsite.text import Fence, Problems, find_fences, inline_text

MARKER_RE = re.compile(r"^\s*<!--\s*([a-z][a-z-]*)(?:\s+(.*?))?\s*-->\s*$")
MARKERS = ("fields", "params", "archive-fields", "gl-fields")
FIELD_OPS = ("create", "update", "generate")
HEADING_RE = re.compile(r"^#{1,6} ")
PARA_SKIP_RE = re.compile(r"^(#|>|\||[-*+] |\d+\. |<|!\[)")
TOKEN = "U8COSTASH{}X"
COMMON_PARAMS = "guide/conventions.md#common-params"


@dataclass
class Context:
    api: object
    meta: object
    labels: object
    renderer: object  # render.Renderer：inline(md)、block(md)
    problems: Problems


@dataclass
class Prepared:
    html_src: str
    md_src: str
    stash: dict[str, str]
    cards: list[Card]
    section_keys: dict[int, set[str]]


@dataclass
class _State:
    page: Page
    ctx: Context
    html_lines: list[str] = field(default_factory=list)
    md_lines: list[str] = field(default_factory=list)
    stash: dict[str, str] = field(default_factory=dict)
    cards: list[Card] = field(default_factory=list)
    keys: dict[int, set[str]] = field(default_factory=dict)
    section: int = -1
    para: list[str] = field(default_factory=list)
    purpose: str = ""  # 最近一个标题（任意级）下的第一段；卡片的用途句
    purpose_open: bool = True  # 最近的标题下还没有遇到段落
    last_card: Card | None = None
    after_card: bool = False
    used_ids: set[str] = field(default_factory=set)

    # ---------- 公共 ----------

    def line_no(self, index: int) -> int:
        return self.page.offset + index + 1

    def error(self, index: int, message: str) -> None:
        self.ctx.problems.add("docs/" + self.page.path, self.line_no(index), message)

    def put(self, html_text: str, md_text: str, indent: str = "") -> None:
        token = TOKEN.format(len(self.stash))
        self.stash[token] = html_text
        self.html_lines += ["", indent + token, ""]
        self.md_lines += md_text.rstrip("\n").split("\n")

    def href(self, target: str) -> str:
        path, _, anchor = target.partition("#")
        return self.page.href_to(path, ".md") + ("#" + anchor if anchor else "")

    def add_keys(self, *values: str) -> None:
        self.keys.setdefault(self.section, set()).update(v for v in values if v)

    # ---------- 行 ----------

    def flush_para(self) -> None:
        if self.para and self.purpose_open and not PARA_SKIP_RE.match(self.para[0]):
            self.purpose, self.purpose_open = inline_text(" ".join(self.para)), False
        self.para = []

    def plain(self, index: int, line: str) -> None:
        self.html_lines.append(line)
        self.md_lines.append(line)
        stripped = line.strip()
        if not stripped:
            self.flush_para()
            return
        self.after_card = False
        if HEADING_RE.match(line):
            self.flush_para()
            self.purpose, self.purpose_open = "", True
            if line.startswith("## "):
                self.section += 1
                self.last_card = None
            return
        self.para.append(stripped)

    def line(self, index: int, line: str) -> None:
        match = MARKER_RE.match(line)
        if match is None:
            self.plain(index, line)
            return
        name, args = match.group(1), (match.group(2) or "").split()
        if name not in MARKERS:
            if self.page.path.startswith(("ref/", "guide/")):
                self.error(index, f"未知的标记 <!-- {name} -->（只收 {', '.join(MARKERS)}）")
            self.plain(index, line)
            return
        self.flush_para()
        try:
            getattr(self, "marker_" + name.replace("-", "_"))(args)
        except (LookupError, ValueError) as exc:
            self.error(index, str(exc).strip("'\""))

    # ---------- 标记 ----------

    def marker_fields(self, args: list[str]) -> None:
        if not args or args[0] not in FIELD_OPS:
            raise ValueError("fields 标记应为 fields create|update [类型] 或 fields generate <来源> [类型]")
        op, rest = args[0], args[1:]
        source = None
        if op == "generate":
            if not rest:
                raise ValueError("fields generate 缺来源类型")
            source, rest = rest[0], rest[1:]
        kind = rest[0] if rest else self.single("types", self.page.types)
        tables = voucher_tables(self.ctx.meta, self.ctx.labels, kind, op, source)
        if source and self.last_card is not None and source not in self.last_card.sources:
            self.last_card.sources.append(source)
        self.attach(tables)
        self.put(fields_html(tables, self.ctx.renderer.inline), fields_md(tables))

    def marker_archive_fields(self, args: list[str]) -> None:
        kind = args[0] if args else self.single("archives", self.page.archives)
        table = archive_table(self.ctx.meta, self.ctx.labels, kind)
        self.attach([table])
        self.put(fields_html([table], self.ctx.renderer.inline, archive=True), fields_md([table], archive=True))

    def marker_gl_fields(self, args: list[str]) -> None:
        tables = gl_tables(self.ctx.meta)
        self.attach(tables)
        self.put(fields_html(tables, self.ctx.renderer.inline), fields_md(tables))

    def marker_params(self, args: list[str]) -> None:
        card = self.last_card
        if card is None or not self.after_card:
            raise ValueError("params 标记必须紧跟在 op 块之后（中间只能有空行和其他标记）")
        operation = self.ctx.api.operation(card.spec.method, card.spec.route) or {}
        card.params = self.ctx.api.params(operation, set(card.spec.discs))
        self.add_keys(*(p.name for p in card.params))
        common = self.href(COMMON_PARAMS)
        r = self.ctx.renderer
        self.put(params_html(card.params, r.inline, r.block, _html_href(common)), params_md(card.params, common))

    def single(self, key: str, values: list[str]) -> str:
        if len(values) != 1:
            raise ValueError(f"页面头部 {key} 不是恰好一个值，标记里要写明类型")
        return values[0]

    def attach(self, tables: list) -> None:
        for table in tables:
            for row in table.rows:
                self.add_keys(row.name, row.label)
        if self.last_card is not None:
            self.last_card.fields.extend(tables)

    # ---------- 围栏 ----------

    def fence(self, fence: Fence) -> None:
        self.flush_para()
        if fence.info == "op":
            self.op(fence)
            return
        self.after_card = False
        code = "\n".join(fence.body)
        if is_json(fence.info):
            code = pretty(code)
        self.put(code_html(fence.info, code), "", fence.indent)
        self.md_lines.pop()  # put 加的空行
        source = self.page.body.splitlines()[fence.start:fence.end + 1]
        if code == "\n".join(fence.body):
            self.md_lines.extend(source)
            return
        # 排版后的 JSON：沿用原围栏行和缩进。
        self.md_lines.append(source[0])
        self.md_lines.extend(fence.indent + line for line in code.split("\n"))
        if fence.end > fence.start + len(fence.body):
            self.md_lines.append(source[-1])

    def op(self, fence: Fence) -> None:
        try:
            spec = parse_op(fence.body, self.line_no(fence.start))
            card = build_card(spec, self.ctx.api, self.ctx.meta, (self.page.path, self.section, self.purpose))
        except ValueError as exc:
            self.error(fence.start, f"op 块：{exc}")
            return
        card.ids = unique_ids(spec.anchors(), self.used_ids)
        if not card.purpose:
            self.ctx.problems.warn("docs/" + self.page.path, self.line_no(fence.start),
                                   "卡片没有用途句（标题下第一段）")
        self.cards.append(card)
        self.last_card, self.after_card = card, True
        self.add_keys(spec.route, spec.path, *spec.values)
        enable = self.href(ENABLE_WRITES)
        self.put(card_html(card, _html_href(enable)), card_md(card, fence.body, enable), fence.indent)


def _html_href(md_href: str) -> str:
    path, sep, anchor = md_href.partition("#")
    if path.endswith(".md"):
        path = path[:-3] + ".html"
    return path + sep + anchor


def code_html(info: str, code: str) -> str:
    parts = info.split(None, 1)
    lang = parts[0] if parts else ""
    caption = parts[1] if len(parts) > 1 else ""
    css = f' class="language-{html.escape(lang)}"' if lang else ""
    label = " · ".join(x for x in (caption, lang) if x)
    return (
        f'<div class="code"><div class="code-bar"><span>{html.escape(label)}</span>'
        '<button class="copy" type="button" aria-label="复制代码">复制</button></div>'
        f"<pre><code{css}>{html.escape(code)}</code></pre></div>"
    )


def prepare(page: Page, ctx: Context) -> Prepared:
    lines = page.body.splitlines()
    fences = {fence.start: fence for fence in find_fences(lines)}
    state = _State(page, ctx)
    index = 0
    while index < len(lines):
        fence = fences.get(index)
        if fence is not None:
            state.fence(fence)
            index = fence.end + 1
            continue
        state.line(index, lines[index])
        index += 1
    state.flush_para()
    return Prepared("\n".join(state.html_lines) + "\n", "\n".join(state.md_lines).rstrip() + "\n",
                    state.stash, state.cards, state.keys)
