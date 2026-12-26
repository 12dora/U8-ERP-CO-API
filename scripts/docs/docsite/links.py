"""链接改写与检查。

页面路径都是 docs/ 下的相对路径（如 ref/sales/sale-order.md）。相对链接：
- 指向站点页面（.md 或 .html）：HTML 里改成 .html，Markdown 原文里保持 .md；锚点必须存在。
- 指向仓库里的其他文件（docs/ 之外，或 docs/ 下不发布的文件）：改成仓库地址下的 blob 链接，没有仓库地址时只留文字。
- 图片（<img src>）：须是 docs/images/ 下存在的文件，HTML 与 Markdown 原文都保持相对地址，构建时整个目录复制到站点。
- 目标不存在：构建错误。绝对地址、mailto、// 开头的原样保留。
"""

from __future__ import annotations

import html
import posixpath
import re
import urllib.parse
from dataclasses import dataclass, field
from pathlib import Path

from docsite.text import Problems, fence_lines

SCHEME_RE = re.compile(r"^[A-Za-z][A-Za-z0-9+.-]*:")
HTML_LINK_RE = re.compile(r'<a\b([^>]*?)\bhref="([^"]*)"([^>]*)>(.*?)</a>', re.DOTALL)
HTML_IMAGE_RE = re.compile(r'<img\b[^>]*?\bsrc="([^"]*)"')
IMAGE_DIR = "images"
MD_LINK_RE = re.compile(r'(?<!!)\[([^\]]*)\]\(([^)\s]+)((?:\s+"[^"]*")?)\)')
CODE_SPAN_RE = re.compile(r"(`+)(.+?)\1")
SITE_FILES = frozenset({"openapi.json", "llms.txt", "catalog.json", "search-index.json"})


@dataclass
class SiteLinks:
    repo_root: Path
    pages: set[str]  # docs/ 下的 .md 路径
    repo_url: str | None = None
    ids: dict[str, set[str]] = field(default_factory=dict)
    docs_root: Path | None = None  # 缺省 repo_root/docs

    def exists(self, repo_path: str) -> bool:
        if repo_path.startswith("docs/"):
            docs = self.docs_root or self.repo_root / "docs"
            return (docs / repo_path[5:]).exists()
        return (self.repo_root / repo_path).exists()

    def blob(self, repo_path: str, anchor: str) -> str | None:
        if not self.repo_url:
            return None
        return f"{self.repo_url.rstrip('/')}/blob/HEAD/{repo_path}{anchor}"

    def resolve(self, href: str, source: str) -> tuple[str, str, str]:
        """返回（种类, 目标, 锚点）。种类：keep / anchor / page / site / repo / missing。"""
        if not href or href.startswith("//") or SCHEME_RE.match(href):
            return "keep", href, ""
        path, sep, fragment = href.partition("#")
        if path.startswith("/"):
            return "missing", path, fragment  # 站点可能部署在子路径下，只认相对链接
        if not path:
            return "anchor", source, fragment
        target = posixpath.normpath(posixpath.join(posixpath.dirname(source), path))
        if target.endswith(".html") and target[:-5] + ".md" in self.pages:
            target = target[:-5] + ".md"
        if target in self.pages:
            return "page", target, fragment
        if target in SITE_FILES or target == "index.html":
            return "site", target, fragment
        repo_path = posixpath.normpath("docs/" + target)
        if repo_path.startswith("../") or not self.exists(repo_path):
            return "missing", repo_path, fragment
        return "repo", repo_path, fragment

    def check_anchor(self, target: str, fragment: str) -> bool:
        ids = self.ids.get(target, set())
        return not fragment or fragment in ids or urllib.parse.unquote(fragment) in ids


def _rel(source: str, target: str) -> str:
    return posixpath.relpath(target, posixpath.dirname(source) or ".")


def _line_of(text: str, href: str) -> int | None:
    for number, line in enumerate(text.splitlines(), 1):
        if href in line:
            return number
    return None


def rewrite_html(body: str, source: str, links: SiteLinks, problems: Problems, src_text: str = "") -> str:
    """改写并检查渲染后 HTML 的 <a ... href>（href 可在任意属性位置）。src_text 只用来给错误标行号。"""

    def repl(match: re.Match[str]) -> str:
        before, href, after, text = match.group(1), html.unescape(match.group(2)), match.group(3), match.group(4)
        new = _html_target(href, source, links, problems, src_text)
        if new is None:
            return text
        return f'<a{before}href="{html.escape(new)}"{after}>{text}</a>'

    return HTML_LINK_RE.sub(repl, body)


def check_images(body: str, source: str, links: SiteLinks, problems: Problems, src_text: str = "") -> None:
    """本站图片须在 docs/images/ 下且存在，否则站点上显示不出来。"""
    for match in HTML_IMAGE_RE.finditer(body):
        src = html.unescape(match.group(1))
        if src.startswith("//") or SCHEME_RE.match(src):
            continue
        target = posixpath.normpath(posixpath.join(posixpath.dirname(source), src))
        if not target.startswith(IMAGE_DIR + "/") or not links.exists("docs/" + target):
            problems.add("docs/" + source, _line_of(src_text, src), f"图片不存在或不在 docs/images/ 下：{src}")


def _html_target(href: str, source: str, links: SiteLinks, problems: Problems, src_text: str) -> str | None:
    kind, target, fragment = links.resolve(href, source)
    anchor = "#" + fragment if fragment else ""
    if kind in ("anchor", "page"):
        if not links.check_anchor(target, fragment):
            problems.add("docs/" + source, _line_of(src_text, href), f"锚点不存在：{href}")
        return anchor if kind == "anchor" else _rel(source, target[:-3] + ".html") + anchor
    if kind == "site":
        return _rel(source, target) + anchor
    if kind == "repo":
        return links.blob(target, anchor)
    if kind == "missing":
        problems.add("docs/" + source, _line_of(src_text, href), f"链接目标不存在：{href}")
    return href


def _md_links(text: str, source: str, links: SiteLinks) -> str:
    def repl(match: re.Match[str]) -> str:
        label, href, title = match.group(1), match.group(2), match.group(3)
        kind, target, fragment = links.resolve(href, source)
        if kind != "repo":
            return match.group(0)
        new = links.blob(target, "#" + fragment if fragment else "")
        return label if new is None else f"[{label}]({new}{title})"

    # 行内代码原样保留，只改代码之外的部分。
    parts = CODE_SPAN_RE.split(text)
    out = []
    i = 0
    while i < len(parts):
        out.append(MD_LINK_RE.sub(repl, parts[i]))
        if i + 2 < len(parts):
            out.append(parts[i + 1] + parts[i + 2] + parts[i + 1])
        i += 3
    return "".join(out)


def rewrite_md(text: str, source: str, links: SiteLinks) -> str:
    """Markdown 原文：站点页面保持 .md 相对链接；仓库文件改成 blob 链接或只留文字；代码块、行内代码不动。
    不报错（HTML 一遍已查过）。"""
    lines = text.split("\n")
    fenced = fence_lines(lines)
    return "\n".join(line if i in fenced else _md_links(line, source, links) for i, line in enumerate(lines))
