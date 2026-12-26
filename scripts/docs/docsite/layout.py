"""页面外框：docs/site/layout.html 模板 + 头部元信息、左侧导航、本页目录。"""

from __future__ import annotations

import html
import re
from dataclasses import dataclass

from docsite.pages import Nav, Page

SITE_NAME = "U8 CO API"
SEARCH_NAME = "用友 U8+ API"
HOME_TITLE = "用友 U8+ REST API 接口文档（非官方）"
TAGLINE = "用友 U8+ 业务组件 HTTP API"
DISCLAIMER = (
    "非官方项目，与用友网络科技股份有限公司没有关联，也未获其认可或赞助。"
    "「用友」「U8」「U8+」是用友网络科技股份有限公司的商标，本站提及仅为说明兼容对象。"
)
SLOT_RE = re.compile(r"\{\{(\w+)\}\}")


def _e(text: str) -> str:
    return html.escape(text, quote=True)


@dataclass
class Frame:
    """一页的外框参数。path 是站点内路径（如 ref/sales/sale-order.html，首页 index.html）。"""

    path: str
    title: str
    description: str
    body: str
    current: str | None = None  # 当前页的 docs/ 路径，导航里高亮
    toc: list[tuple[str, str]] | None = None
    source: str | None = None  # 仓库内源文件路径（页脚「查看源文件」）
    md_path: str | None = None  # 同名 Markdown 原文（站点内路径）
    noindex: bool = False
    root: str | None = None  # 覆盖相对根路径（404 页用绝对地址）


@dataclass
class SiteInfo:
    nav: Nav
    site_url: str | None
    repo_url: str | None
    template: str


def site_base(site_url: str | None) -> str | None:
    return site_url.rstrip("/") + "/" if site_url else None


def _root(path: str) -> str:
    return "../" * path.count("/")


def doc_title(frame: Frame) -> str:
    """<title> 和 og:title：带产品全称，供搜索结果和浏览器标签使用。正文标题和导航仍用页面自己的标题。"""
    if frame.path == "index.html":
        return HOME_TITLE
    is_interface = frame.path.startswith("ref/") and not frame.path.endswith("/overview.html")
    return f"{frame.title}{'接口' if is_interface else ''} · {SEARCH_NAME}"


def _meta(frame: Frame, info: SiteInfo) -> str:
    title, desc = _e(doc_title(frame)), _e(frame.description)
    lines = [
        f'<meta name="description" content="{desc}">',
        '<meta property="og:type" content="article">',
        f'<meta property="og:site_name" content="{SITE_NAME}">',
        f'<meta property="og:title" content="{title}">',
        f'<meta property="og:description" content="{desc}">',
        '<meta property="og:locale" content="zh_CN">',
    ]
    if frame.noindex:
        lines.append('<meta name="robots" content="noindex">')
    base = site_base(info.site_url)
    if base and not frame.noindex:
        url = _e(base + ("" if frame.path == "index.html" else frame.path))
        lines += [f'<link rel="canonical" href="{url}">', f'<meta property="og:url" content="{url}">']
    if frame.md_path:
        lines.append(f'<link rel="alternate" type="text/markdown" href="{_e(_rel_md(frame))}">')
    return "\n".join(lines)


def _rel_md(frame: Frame) -> str:
    return frame.md_path.rsplit("/", 1)[-1] if frame.md_path else ""


def _link(page: Page, current: str | None, root: str) -> str:
    mark = ' aria-current="page"' if page.path == current else ""
    return f'<li><a href="{_e(root)}{_e(page.html_path)}"{mark}>{_e(page.title)}</a></li>'


def nav_html(nav: Nav, current: str | None, root: str) -> str:
    by_path = {page.path: page for page in nav.pages}
    out = []
    for section in nav.sections:
        out.append(f'<div class="nav-section"><p class="nav-title">{_e(section["title"])}</p><ul>')
        out += [_link(by_path[item["path"]], current, root) for item in section.get("pages", [])]
        for group in section.get("groups", []):
            pages = [by_path[item["path"]] for item in group.get("pages", [])]
            opened = " open" if any(page.path == current for page in pages) else ""
            items = "".join(_link(page, current, root) for page in pages)
            out.append(f'<li><details class="nav-group"{opened}><summary>{_e(group["title"])}</summary>'
                       f"<ul>{items}</ul></details></li>")
        out.append("</ul></div>")
    return "".join(out)


def toc_html(toc: list[tuple[str, str]] | None) -> str:
    if not toc:
        return ""
    items = "".join(f'<li><a href="#{_e(anchor)}">{_e(text)}</a></li>' for anchor, text in toc)
    return f'<nav class="toc" aria-label="本页"><p class="toc-title">本页</p><ul>{items}</ul></nav>'


def _footer(frame: Frame, info: SiteInfo) -> str:
    parts = [_e(DISCLAIMER), "Apache License 2.0。"]
    if frame.md_path:
        parts.append(f'<a href="{_e(_rel_md(frame))}">Markdown 原文</a>')
    if info.repo_url and frame.source:
        parts.append(f'<a href="{_e(info.repo_url.rstrip("/"))}/blob/HEAD/{_e(frame.source)}">查看源文件</a>')
    return " ".join(parts)


def render_frame(frame: Frame, info: SiteInfo) -> str:
    root = frame.root if frame.root is not None else _root(frame.path)
    repo = (
        f'<a class="top-link" href="{_e(info.repo_url.rstrip("/"))}">仓库</a>' if info.repo_url else ""
    )
    toc = toc_html(frame.toc)
    slots = {
        "title": _e(doc_title(frame)),
        "meta": _meta(frame, info),
        "root": _e(root),
        "site_name": SITE_NAME,
        "tagline": _e(TAGLINE),
        "nav": nav_html(info.nav, frame.current, root),
        "content": frame.body,
        "toc": toc,
        "layout_class": "has-toc" if toc else "no-toc",
        "repo_link": repo,
        "footer": _footer(frame, info),
    }
    return SLOT_RE.sub(lambda m: slots.get(m.group(1), m.group(0)), info.template)
