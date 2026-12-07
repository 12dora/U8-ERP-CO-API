"""Markdown → HTML（Python-Markdown 3.7）。只有这里导入 markdown。"""

from __future__ import annotations

import html
import re
from dataclasses import dataclass

from docsite.text import fence_lines

EXTENSIONS = ["tables", "fenced_code", "toc", "attr_list", "md_in_html", "sane_lists"]
LIST_INDENT_RE = re.compile(r"^ {1,3}(?=(?:[-*+]|\d+\.) )")
ID_RE = re.compile(r'\bid="([^"]+)"')
STASH_RE = re.compile(r"<p>\s*(U8COSTASH\d+X)\s*</p>|(U8COSTASH\d+X)")
SUMMARY_P_RE = re.compile(r"<p>\s*(<summary>.*?</summary>)\s*</p>", re.DOTALL)
BARE_TABLE_RE = re.compile(r"<table>(.*?)</table>", re.DOTALL)
EXPLICIT_ID_RE = re.compile(r"\{#([\w-]+)\s*\}")
INLINE_CODE_RE = re.compile(r"`([^`]+)`")


def unstash(body: str, stash: dict[str, str]) -> str:
    """一遍替换占位符（换进来的 HTML 不再扫描）；不认识的占位原样保留。"""
    return STASH_RE.sub(lambda m: stash.get(m.group(1) or m.group(2), m.group(0)), body)


def tidy(body: str) -> str:
    """md_in_html 把 <summary> 包进 <p>；Markdown 表格套上横向滚动容器。"""
    body = SUMMARY_P_RE.sub(r"\1", body)
    return BARE_TABLE_RE.sub(r'<div class="table-wrap"><table>\1</table></div>', body)


def github_slug(value: str, separator: str = "-") -> str:
    """与 GitHub 的标题锚点一致：小写，去掉标点（保留汉字、字母、数字、- 和 _），空格换成 -。"""
    value = re.sub(r"<[^>]+>", "", value).strip().lower()
    value = re.sub(r"[^\w\- ]", "", value)
    return value.replace(" ", separator)


def normalize_list_indent(text: str) -> str:
    """GitHub 允许 2～3 个空格缩进的子列表，Python-Markdown 要 4 个；代码块内不动。"""
    lines = text.splitlines()
    fenced = fence_lines(lines)
    out = [line if i in fenced else LIST_INDENT_RE.sub("    ", line) for i, line in enumerate(lines)]
    return "\n".join(out) + "\n"


@dataclass
class Rendered:
    html: str
    h2: list[tuple[str, str]]  # （id, 文字），按出现顺序
    ids: set[str]


def _h2(tokens: list[dict]) -> list[tuple[str, str]]:
    found: list[tuple[str, str]] = []
    for token in tokens:
        if token.get("level") == 2:
            found.append((token["id"], html.unescape(re.sub(r"<[^>]+>", "", token["name"]))))
        found += _h2(token.get("children") or [])
    return found


class Renderer:
    def __init__(self):
        import markdown  # 只在构建时需要：uv run --with markdown==3.7

        self._markdown = markdown

    def _converter(self):
        return self._markdown.Markdown(
            extensions=EXTENSIONS,
            extension_configs={"toc": {"slugify": github_slug, "permalink": False}},
            output_format="html",
        )

    def page(self, source: str, stash: dict[str, str]) -> Rendered:
        converter = self._converter()
        body = converter.convert(normalize_list_indent(source))
        body = tidy(unstash(body, stash))
        return Rendered(body, _h2(converter.toc_tokens), set(ID_RE.findall(body)))

    def block(self, text: str) -> str:
        return self._converter().convert(normalize_list_indent(text))

    def inline(self, text: str) -> str:
        out = self.block(text).strip()
        if out.startswith("<p>") and out.endswith("</p>") and out.count("<p>") == 1:
            out = out[3:-4]
        return out


class PlainRenderer:
    """没有 markdown 时的退路（测试用）：只处理反引号，正文原样转义。"""

    def page(self, source: str, stash: dict[str, str]) -> Rendered:
        body = "<pre>" + html.escape(source) + "</pre>"
        body = unstash(body, stash)
        # 不渲染标题，但显式 {#id} 照样算锚点，链接检查才有意义。
        return Rendered(body, [], set(ID_RE.findall(body)) | set(EXPLICIT_ID_RE.findall(source)))

    def block(self, text: str) -> str:
        return "<p>" + self.inline(text) + "</p>"

    def inline(self, text: str) -> str:
        return INLINE_CODE_RE.sub(r"<code>\1</code>", html.escape(text, quote=False))
