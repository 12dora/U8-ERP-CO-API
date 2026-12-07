"""通用文本工具：围栏代码块扫描、首段、行内 Markdown 去除、构建错误收集。"""

from __future__ import annotations

import html
import re
from dataclasses import dataclass, field

FENCE_OPEN_RE = re.compile(r"^(?P<indent>[ \t]*)(?P<fence>`{3,}|~{3,})[ \t]*(?P<info>[^`]*?)[ \t]*$")
# 真正的 HTML 标签（字母开头的标签名）；<第一段>、<键> 这类占位不是标签，保留。
HTML_TAG_RE = re.compile(r"</?[A-Za-z][A-Za-z0-9-]*(?:\s[^<>]*)?/?>")
CODE_SPAN_RE = re.compile(r"(`+)(.+?)\1")
MD_LINK_RE = re.compile(r"!?\[([^\]]*)\]\(([^)\s]*)(?:\s+\"[^\"]*\")?\)")


class BuildError(Exception):
    """构建失败：problems 是全部问题（页面:行 说明）。"""

    def __init__(self, problems: list[str]):
        super().__init__("\n".join(problems))
        self.problems = problems


@dataclass
class Problems:
    items: list[str] = field(default_factory=list)
    warnings: list[str] = field(default_factory=list)  # 只提示，不让构建失败

    def warn(self, page: str, line: int | None, message: str) -> None:
        where = f"{page}:{line}" if line else page
        self.warnings.append(f"{where}: {message}")

    def add(self, page: str, line: int | None, message: str) -> None:
        where = f"{page}:{line}" if line else page
        self.items.append(f"{where}: {message}")

    def raise_if_any(self) -> None:
        if self.items:
            raise BuildError(sorted(set(self.items)))


@dataclass
class Fence:
    start: int  # 开围栏所在行（0 起）
    end: int  # 关围栏所在行；没关上时为最后一行
    indent: str
    info: str
    body: list[str]


def _closes(line: str, fence: str) -> bool:
    stripped = line.strip()
    return bool(stripped) and stripped == fence[0] * len(stripped) and len(stripped) >= len(fence)


def _dedent(line: str, indent: str) -> str:
    return line[len(indent):] if line.startswith(indent) else line.lstrip(" \t")


def find_fences(lines: list[str]) -> list[Fence]:
    """全部围栏代码块（``` 或 ~~~，可缩进在列表里）。"""
    fences: list[Fence] = []
    i = 0
    while i < len(lines):
        match = FENCE_OPEN_RE.match(lines[i])
        if match is None:
            i += 1
            continue
        fence, indent = match.group("fence"), match.group("indent")
        j = i + 1
        while j < len(lines) and not _closes(lines[j], fence):
            j += 1
        end = min(j, len(lines) - 1)
        body = [_dedent(line, indent) for line in lines[i + 1:j]]
        fences.append(Fence(i, end, indent, match.group("info").strip(), body))
        i = j + 1
    return fences


def inline_text(text: str) -> str:
    """去掉行内 Markdown：链接留文字，去反引号、粗体、HTML 标签、{#id}，合并空白。"""
    text = MD_LINK_RE.sub(r"\1", text)
    text = re.sub(r"\{[#.][^}]*\}", "", text)
    text = HTML_TAG_RE.sub("", text)
    text = text.replace("`", "").replace("**", "")
    return re.sub(r"\s+", " ", text).strip()


def first_paragraph(text: str | None) -> str:
    """第一段（空行之前），去掉 Markdown 标记后的一行文字。"""
    if not text:
        return ""
    para = re.split(r"\n\s*\n", text.strip(), maxsplit=1)[0]
    return inline_text(para)


def first_sentence(text: str | None) -> str:
    para = first_paragraph(text)
    match = re.match(r"(.+?[。！？])", para)
    return match.group(1) if match else para


SKIP_BLOCK_RE = re.compile(r"^(#|>|\||[-*+] |\d+\. |```|~~~|\[|!\[|<)")


def fence_lines(lines: list[str]) -> set[int]:
    """围栏代码块占的行号（含开、关围栏行），按 find_fences 的规则配对。"""
    found: set[int] = set()
    for fence in find_fences(lines):
        found.update(range(fence.start, fence.end + 1))
    return found


def describe(markdown_text: str, limit: int = 120) -> str:
    """第一段正文：跳过标题、引用、列表、表格、代码块和 HTML 行。"""
    lines = markdown_text.splitlines()
    fenced = fence_lines(lines)
    block: list[str] = []
    for index, line in enumerate(lines + [""]):
        if index in fenced:
            block = []
            continue
        if line.strip():
            block.append(line.strip())
            continue
        if block and not SKIP_BLOCK_RE.match(block[0]):
            return truncate(inline_text(" ".join(block)), limit)
        block = []
    return ""


def truncate(text: str, limit: int) -> str:
    if len(text) <= limit:
        return text
    cut = text[: limit - 1]
    pos = cut.rfind("。")
    if pos >= limit // 2:
        return cut[: pos + 1]
    return cut.rstrip() + "…"


def escape_outside_code(text: str) -> str:
    """数据里的说明文字交给 Markdown 之前：行内代码之外的 < > & 转义，免得被当成 HTML 原样输出。"""
    parts = CODE_SPAN_RE.split(text)
    out = []
    for i in range(0, len(parts), 3):
        out.append(html.escape(parts[i], quote=False))
        if i + 2 < len(parts):
            out.append(parts[i + 1] + parts[i + 2] + parts[i + 1])
    return "".join(out)


def md_cell(text: str) -> str:
    """Markdown 表格单元格：竖线转义，换行合并。"""
    return re.sub(r"\s+", " ", str(text)).replace("|", "\\|").strip()
