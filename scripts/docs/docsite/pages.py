"""页面清单：docs/nav.json 与页面头部（front matter）。"""

from __future__ import annotations

import json
import posixpath
import re
from dataclasses import dataclass, field
from pathlib import Path

KEY_RE = re.compile(r"^([A-Za-z_][A-Za-z0-9_-]*)\s*:\s*(.*)$")
COMMENT_RE = re.compile(r"(?:^|\s{2,})#.*$")  # 值后两个以上空格加 #，或整个值就是注释
LIST_KEYS = ("types", "archives")


def parse_front_matter(text: str) -> tuple[dict[str, str], str, int]:
    """返回（头部键值, 正文, 正文前的行数）。没有头部时原样返回正文。

    头部是第一行 --- 与下一行 --- 之间的 key: value 行；值后两个以上空格加 # 的部分是注释。
    """
    lines = text.splitlines()
    if not lines or lines[0].strip() != "---":
        return {}, text, 0
    meta: dict[str, str] = {}
    for index in range(1, len(lines)):
        line = lines[index]
        if line.strip() == "---":
            body = "\n".join(lines[index + 1:])
            return meta, body + ("\n" if text.endswith("\n") else ""), index + 1
        match = KEY_RE.match(line)
        if match is None:
            if line.strip():
                raise ValueError(f"第 {index + 1} 行不是 key: value")
            continue
        meta[match.group(1)] = COMMENT_RE.sub("", match.group(2)).strip()
    raise ValueError("头部没有结束的 ---")


def split_list(value: str | None) -> list[str]:
    return [item.strip() for item in (value or "").split(",") if item.strip()]


@dataclass
class Page:
    path: str  # docs/ 下的路径，如 ref/sales/sale-order.md
    title: str
    section: str
    group: str | None = None
    generated: str | None = None
    meta: dict[str, str] = field(default_factory=dict)
    body: str = ""
    offset: int = 0  # 正文第 1 行在源文件里的行号减 1

    @property
    def html_path(self) -> str:
        return self.path[:-3] + ".html"

    @property
    def summary(self) -> str:
        return self.meta.get("summary", "")

    @property
    def types(self) -> list[str]:
        return split_list(self.meta.get("types"))

    @property
    def archives(self) -> list[str]:
        return split_list(self.meta.get("archives"))

    def href_to(self, other: str, suffix: str = ".html") -> str:
        """从本页到 other（docs/ 下 .md 路径）的相对链接。"""
        target = other[:-3] + suffix if other.endswith(".md") else other
        return posixpath.relpath(target, posixpath.dirname(self.path) or ".")

    @property
    def root(self) -> str:
        depth = self.path.count("/")
        return "../" * depth


@dataclass
class Nav:
    site: str
    sections: list[dict]
    pages: list[Page]

    def page(self, path: str) -> Page | None:
        for page in self.pages:
            if page.path == path:
                return page
        return None


def _page(item: dict, section: str, group: str | None) -> Page:
    return Page(item["path"], item["title"], section, group, item.get("generated"))


def load_nav(path: Path) -> Nav:
    data = json.loads(path.read_text(encoding="utf-8"))
    pages: list[Page] = []
    for section in data.get("sections", []):
        for item in section.get("pages", []):
            pages.append(_page(item, section["title"], None))
        for group in section.get("groups", []):
            for item in group.get("pages", []):
                pages.append(_page(item, section["title"], group["title"]))
    return Nav(data.get("site", ""), data.get("sections", []), pages)


def read_page(page: Page, docs: Path) -> None:
    """读入页面源文件，解析头部。生成页没有源文件时正文为空。"""
    source = docs / page.path
    if not source.exists():
        if page.generated:
            return
        raise FileNotFoundError(f"nav.json 列出的页面不存在：docs/{page.path}")
    text = source.read_text(encoding="utf-8")
    try:
        page.meta, page.body, page.offset = parse_front_matter(text)
    except ValueError as exc:
        raise ValueError(f"docs/{page.path}: 头部格式错误：{exc}") from exc
    page.title = page.meta.get("title") or page.title
