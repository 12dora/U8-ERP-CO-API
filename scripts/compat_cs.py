"""C# 源码读取：把 co/bridge/src/*.cs 里的字符串常量读成 SQL 片段，并报告表名不在常量里的拼接处。

由 scripts/gen-compat-refs.py 使用（cs_literals 给生成器，concat_sites 给测试）。
"""

from __future__ import annotations

import re


def _skip_char(text: str, i: int) -> int:
    """C# 字符常量 'x'、'\\n'、'\\u0041'：返回结束引号之后的位置。"""
    j = i + 1
    while j < len(text) and text[j] != "'":
        j += 2 if text[j] == "\\" else 1
    return j + 1


def _read_regular(text: str, i: int) -> tuple[str, int]:
    """普通字符串 "..."（i 指向开引号）：返回内容和结束引号之后的位置。转义只保留被转义的字符本身。"""
    out = []
    j = i + 1
    while j < len(text) and text[j] != '"' and text[j] != "\n":
        if text[j] == "\\" and j + 1 < len(text):
            out.append(" ")
            j += 2
            continue
        out.append(text[j])
        j += 1
    return "".join(out), j + 1


def _read_verbatim(text: str, i: int) -> tuple[str, int]:
    """逐字字符串 @"..."（i 指向 @）：两个双引号是一个双引号。"""
    out = []
    j = i + 2
    while j < len(text):
        if text[j] == '"':
            if j + 1 < len(text) and text[j + 1] == '"':
                out.append('"')
                j += 2
                continue
            return "".join(out), j + 1
        out.append(text[j])
        j += 1
    return "".join(out), j


def _skip_comment(text: str, i: int) -> int:
    """// 或 /* */ 注释：返回注释之后的位置；不是注释返回 i。"""
    if text.startswith("//", i):
        end = text.find("\n", i)
        return len(text) if end < 0 else end
    if text.startswith("/*", i):
        end = text.find("*/", i + 2)
        return len(text) if end < 0 else end + 2
    return i


def _read_literal(text: str, i: int) -> tuple[str, int]:
    """i 指向 " 或 @"：读一个字符串常量。"""
    return _read_verbatim(text, i) if text[i] == "@" else _read_regular(text, i)


def _skip_blank(text: str, i: int) -> int:
    """跳过空白和注释。"""
    while i < len(text):
        if text[i].isspace():
            i += 1
            continue
        after = _skip_comment(text, i)
        if after == i:
            break
        i = after
    return i


def _after_plus(text: str, i: int) -> int:
    """i 之后（跳过空白和注释）若是 +，返回 + 之后下一个有效字符的位置；否则返回 -1。"""
    j = _skip_blank(text, i)
    if j >= len(text) or text[j] != "+":
        return -1
    return _skip_blank(text, j + 1)


def _next_concat(text: str, i: int) -> int:
    """i 之后若是 + 再接字符串常量，返回那个常量的起点；否则返回 -1。"""
    j = _after_plus(text, i)
    return j if j >= 0 and (text.startswith('"', j) or text.startswith('@"', j)) else -1


_OBJECT_WORDS = r"(?:FROM|JOIN|INTO|UPDATE|USING|APPLY|EXEC|EXECUTE|TABLE)"
_OBJECT_KEYWORD_END = re.compile(r"\b" + _OBJECT_WORDS + r"\s*\Z", re.I)
# 常量里对象位置上的 string.Format 占位符（FROM {0}、FROM {0}_extradefine）。{0}UAP_Report、{0}..T 这样的库前缀后面表名可见，不算。
_FORMAT_SITE = re.compile(
    r"\b(?:" + _OBJECT_WORDS + r"|DELETE|MERGE)\s+(?:(?:\[\w+\]|\w+)?\.)*\[?\{\d+\}(?!\]?[A-Za-z.\[{])", re.I
)
_NAME_LITERAL = re.compile(r'"((?:\[\w+\]|\w+)(?:\.(?:\[\w+\]|\w*))*)"')


def _alternatives(text: str, i: int, body: str) -> list[str]:
    """body 以 FROM / JOIN 等结尾、之后是 + (c ? "A" : "B") 这样的括号表达式时，括号里是对象名的常量：每个备选拼在 body 之后成一段。"""
    j = _after_plus(text, i)
    if j < 0 or not text.startswith("(", j) or not _OBJECT_KEYWORD_END.search(body):
        return []
    depth, k = 0, j
    while k < len(text):
        if text[k] == '"':
            k = _read_regular(text, k)[1]
            continue
        depth += (text[k] == "(") - (text[k] == ")")
        k += 1
        if depth == 0:
            break
    return [body + " " + m.group(1) for m in _NAME_LITERAL.finditer(text[j:k])]


def _after_append(text: str, i: int) -> int:
    """i 之后若是 ).Append( （StringBuilder 链式调用），返回实参的起点；否则返回 -1。"""
    for token in (")", ".", "Append", "("):
        i = _skip_blank(text, i)
        if not text.startswith(token, i):
            return -1
        i += len(token)
    return _skip_blank(text, i)


def concat_sites(text: str) -> list[tuple[int, str]]:
    """C# 源码里表名不在字符串常量里的 SQL 拼接处（行号, 片段）：「对象关键字结尾的常量」之后接 + 非常量或 ).Append(非常量)，
    以及常量里对象位置上的 {0} 占位符（string.Format 模板）。这些地方扫不到表名，变量的值若只以裸常量出现或由代码拼出来，
    要列进 EXTRA_OBJECTS。供测试把新出现的拼接处报给评审。"""
    sites = []
    i = 0
    while i < len(text):
        after = _skip_comment(text, i)
        if after != i:
            i = after
            continue
        ch = text[i]
        if ch == '"' or (ch == "@" and text.startswith('@"', i)):
            start = i
            body, i = _read_literal(text, i)
            while True:
                nxt = _next_concat(text, i)
                if nxt < 0:
                    break
                more, i = _read_literal(text, nxt)
                body += more
            for match in _FORMAT_SITE.finditer(body):
                snippet = " ".join(body[match.start():match.end() + 40].split())
                sites.append((text.count("\n", 0, start) + 1, snippet))
            if _OBJECT_KEYWORD_END.search(body):
                j = _after_plus(text, i)
                if j < 0:
                    j = _after_append(text, i)
                if j >= 0 and not text.startswith('"', j) and not text.startswith('@"', j):
                    sites.append((text.count("\n", 0, j) + 1, " ".join(text[j:j + 60].split())))
        elif ch == "'":
            i = _skip_char(text, i)
        else:
            i += 1
    return sites


def cs_literals(text: str) -> list[str]:
    """C# 源码里可能含库对象名的字符串常量的内容（跳过注释和字符常量）。
    "…" + "…" 这样直接相连的常量先拼成一个（SQL 常被拆在多行里）。"""
    found = []
    i = 0
    while i < len(text):
        after = _skip_comment(text, i)
        if after != i:
            i = after
            continue
        ch = text[i]
        if ch == '"' or (ch == "@" and text.startswith('@"', i)):
            body, i = _read_literal(text, i)
            while True:
                nxt = _next_concat(text, i)
                if nxt < 0:
                    break
                more, i = _read_literal(text, nxt)
                body += more
            found.append(body)
            found.extend(_alternatives(text, i, body))
        elif ch == "'":
            i = _skip_char(text, i)
        else:
            i += 1
    return found
