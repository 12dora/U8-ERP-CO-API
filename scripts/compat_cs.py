"""C# 源码读取：把 co/bridge/src/*.cs 里的字符串常量读成 SQL 片段，并报告表名不在常量里的拼接处。

记号读取 tokens 由本文件和 SQL 门禁（scripts/quality/sql）共用；cs_literals 和按结构取常量的 call_args / initializer_rows /
assigned 给 scripts/gen-compat-refs.py，concat_sites 给测试和门禁，constants 给兼容性覆盖测试。
"""

from __future__ import annotations

import re


_TOKEN = re.compile(
    r"""(?P<skip>\s+|//[^\n]*|/\*.*?(?:\*/|\Z)|\#[^\n]*)|(?P<verb>@"(?:[^"]|"")*"?)|(?P<str>"(?:[^"\\\n]|\\.)*"?)"""
    r"""|(?P<chr>'(?:[^'\\]|\\.)*'?)|(?P<num>\d[\w.]*)|(?P<word>@?[^\W\d]\w*)|(?P<op>\+\+|--|=>|[-+*/|&=!<>]=|&&|\|\||\?\?|.)""",
    re.S,
)
_ESCAPE = re.compile(r"\\(u[0-9a-fA-F]{4}|x[0-9a-fA-F]{1,4}|.)", re.S)
_ESCAPED = {"n": "\n", "r": "\r", "t": "\t", "0": "\0", "a": "\a", "b": "\b", "f": "\f", "v": "\v"}
_KINDS = {"verb": "s", "str": "s", "chr": "c", "num": "n", "word": "i", "op": "p"}


def _unescape(match: re.Match) -> str:
    body = match.group(1)
    if len(body) > 1:
        return chr(int(body[1:], 16))
    return _ESCAPED.get(body, body)


def tokens(text: str) -> list[tuple[str, str, int, int]]:
    """C# 源码的记号（种类, 文本, 位置, 行号），不含空白、注释和 # 指令行。种类：s 字符串（文本是转义后的内容）、c 字符常量、
    n 数字、i 标识符和关键字、p 运算符和标点。"""
    found = []
    line, seen = 1, 0
    for match in _TOKEN.finditer(text):
        name = match.lastgroup
        if name == "skip":
            continue
        start = match.start()
        line += text.count("\n", seen, start)
        seen = start
        body = match.group()
        if name == "verb":
            body = body[2:-1].replace('""', '"')
        elif name in ("str", "chr"):
            body = _ESCAPE.sub(_unescape, body[1:-1]) if "\\" in body else body[1:-1]
        elif name == "word":
            body = body.lstrip("@")
        found.append((_KINDS[name], body, start, line))
    return found


_OBJECT_WORDS = r"(?:FROM|JOIN|INTO|UPDATE|USING|APPLY|EXEC|EXECUTE|TABLE)"
_OBJECT_KEYWORD_END = re.compile(r"\b" + _OBJECT_WORDS + r"\s*\Z", re.I)
# 常量里对象位置上的 string.Format 占位符（FROM {0}、FROM {0}_extradefine）。{0}UAP_Report、{0}..T 这样的库前缀后面表名可见，不算。
_FORMAT_SITE = re.compile(
    r"\b(?:" + _OBJECT_WORDS + r"|DELETE|MERGE)\s+(?:(?:\[\w+\]|\w+)?\.)*\[?\{\d+\}(?!\]?[A-Za-z.\[{])", re.I
)
_NAME = re.compile(r"(?:\[\w+\]|\w+)(?:\.(?:\[\w+\]|\w*))*")


def _joined(toks: list) -> list[tuple[str, int, int]]:
    """每组由 + 直接相连的字符串常量：（拼好的内容, 第一个记号的下标, 之后第一个记号的下标）。"""
    found, i = [], 0
    while i < len(toks):
        if toks[i][0] != "s":
            i += 1
            continue
        start, body = i, toks[i][1]
        i += 1
        while _is(toks, i, "+") and i + 1 < len(toks) and toks[i + 1][0] == "s":
            body += toks[i + 1][1]
            i += 2
        found.append((body, start, i))
    return found


def _is(toks: list, i: int, *marks: str) -> bool:
    """从 i 起依次是这些标点或名字。"""
    return [t[1] for t in toks[i:i + len(marks)] if t[0] != "s"] == list(marks)


def _alternatives(toks: list, i: int, body: str) -> list[str]:
    """body 以 FROM / JOIN 等结尾、之后是 + (c ? "A" : "B") 这样的括号表达式时，括号里是对象名的常量：每个备选拼在 body 之后成一段。"""
    if not _is(toks, i, "+", "(") or not _OBJECT_KEYWORD_END.search(body):
        return []
    found, depth = [], 0
    for kind, text, _, _ in toks[i + 1:]:
        if kind == "s" and _NAME.fullmatch(text):
            found.append(body + " " + text)
        depth += (kind == "p") * ((text == "(") - (text == ")"))
        if depth == 0:
            break
    return found


def concat_sites(text: str) -> list[tuple[int, str]]:
    """C# 源码里表名不在字符串常量里的 SQL 拼接处（行号, 片段）：「对象关键字结尾的常量」之后接 + 非常量或 ).Append(非常量)，
    以及常量里对象位置上的 {0} 占位符（string.Format 模板）。这些地方扫不到表名，变量的值若只以裸常量出现或由代码拼出来，
    要在 scripts/compat_registries.py 里有规则或列进 compat-extra-objects.txt。
    供测试把新出现的拼接处报给评审。"""
    toks = tokens(text)
    sites = []
    for body, start, i in _joined(toks):
        for match in _FORMAT_SITE.finditer(body):
            sites.append((toks[start][3], " ".join(body[match.start():match.end() + 40].split())))
        if not _OBJECT_KEYWORD_END.search(body):
            continue
        after = i + 1 if _is(toks, i, "+") else i + 4 if _is(toks, i, ")", ".", "Append", "(") else len(toks)
        if after < len(toks) and toks[after][0] != "s":
            sites.append((toks[after][3], " ".join(text[toks[after][2]:toks[after][2] + 60].split())))
    return sites


def cs_literals(text: str) -> list[str]:
    """C# 源码里可能含库对象名的字符串常量的内容（跳过注释和字符常量）。
    "…" + "…" 这样直接相连的常量先拼成一个（SQL 常被拆在多行里）。"""
    toks = tokens(text)
    return [part for body, _, i in _joined(toks) for part in [body, *_alternatives(toks, i, body)]]


_OPEN = {"(": ")", "{": "}", "[": "]"}
_CLOSE = frozenset(_OPEN.values())


def _mark(tok: tuple) -> str:
    return tok[1] if tok[0] == "p" else ""


def group(toks: list, i: int) -> tuple[list[list], int]:
    """i 指向开括号：返回按顶层逗号分开的各项（记号列表）和配对闭括号的下标。"""
    items: list[list] = [[]]
    depth = 0
    for j in range(i, len(toks)):
        mark = _mark(toks[j])
        depth += (mark in _OPEN) - (mark in _CLOSE)
        if depth == 0:
            return [item for item in items if item], j
        if depth == 1 and mark == ",":
            items.append([])
        elif j > i:
            items[-1].append(toks[j])
    return [item for item in items if item], len(toks) - 1


def _words(toks: list, name: str) -> list[int]:
    """名字（正则，整词匹配）出现的下标。"""
    found = re.compile(name)
    return [i for i, t in enumerate(toks) if t[0] == "i" and found.fullmatch(t[1])]


def strings(item: list) -> list[str]:
    return [t[1] for t in item if t[0] == "s"]


def call_args(toks: list, name: str) -> list[list[list]]:
    """每一处 name(…) 调用（含 new name(…)）的实参列表。"""
    return [group(toks, i + 1)[0] for i in _words(toks, name) if i + 1 < len(toks) and _mark(toks[i + 1]) == "("]


def _initializer(toks: list, i: int) -> int | None:
    """toks[i] 是一个名字：它定义的花括号初始化块（或方法体）开括号的下标；先遇到分号或多出的闭括号时没有。"""
    depth = 0
    for j in range(i + 1, len(toks)):
        mark = _mark(toks[j])
        if mark == "{" and depth == 0:
            return j
        depth += (mark in ("(", "[")) - (mark in (")", "]"))
        if depth < 0 or (depth == 0 and mark in (";", "}")):
            return None
    return None


def initializer_rows(toks: list, name: str) -> list[list[list]]:
    """name 的初始化块里最内层的花括号行（没有内层时就是块本身），每行是各项的记号列表。"""
    rows = []
    for i in _words(toks, name):
        start = _initializer(toks, i)
        if start is None:
            continue
        end = group(toks, start)[1]
        opens: list[int] = []
        nested = [False]
        for j in range(start, end + 1):
            if _mark(toks[j]) == "{":
                nested[-1] = True
                opens.append(j)
                nested.append(False)
            elif _mark(toks[j]) == "}":
                first = opens.pop()
                if not nested.pop():
                    rows.append(group(toks, first)[0])
    return rows


def assigned(toks: list, name: str) -> list[str]:
    """name = … 右边（到同层的逗号、分号或闭括号为止）的字符串常量；右边是 条件 ? 甲 : 乙 时不取条件里的常量。"""
    found = []
    for i in _words(toks, name):
        if i + 1 >= len(toks) or _mark(toks[i + 1]) != "=":
            continue
        depth, values = 0, []
        for tok in toks[i + 2:]:
            mark = _mark(tok)
            depth += (mark in _OPEN) - (mark in _CLOSE)
            if depth < 0 or (depth == 0 and mark in (",", ";")):
                break
            if depth == 0 and mark == "?":
                values = []
            elif tok[0] == "s":
                values.append(tok[1])
        found += values
    return found


def _term(parts: list, i: int, local: dict, outer: dict) -> tuple[str | None, int]:
    """常量表达式里从 i 起的一项（字符串、本处常量名、类.常量名）：返回值和项的记号个数。"""
    if parts[i][0] == "s":
        return parts[i][1], 1
    if i + 2 < len(parts) and _mark(parts[i + 1]) == ".":
        return outer.get(parts[i][1] + "." + parts[i + 2][1]), 3
    return local.get(parts[i][1]), 1


def _value(parts: list, local: dict, outer: dict) -> str | None:
    """以 + 相连的常量表达式的值；有一项取不到就是 None。"""
    found, i = [], 0
    while i < len(parts):
        if _mark(parts[i]) == "+":
            i += 1
            continue
        value, used = _term(parts, i, local, outer)
        if value is None:
            return None
        found.append(value)
        i += used
    return "".join(found)


def constants(toks: list, outer: dict[str, str] | None = None) -> dict[str, str]:
    """const string 名 = …; 的名字和值（值是字符串、其他常量以 + 相连）。outer 给出 "类.常量名" 的值。"""
    raw = {}
    for i, tok in enumerate(toks):
        if tok[1] != "const" or i + 3 >= len(toks) or toks[i + 1][1] != "string" or _mark(toks[i + 3]) != "=":
            continue
        end = next(j for j in range(i + 4, len(toks)) if _mark(toks[j]) in (";", ","))
        raw[toks[i + 2][1]] = toks[i + 4:end]
    found: dict[str, str] = {}
    for _ in range(3):
        for name, parts in raw.items():
            value = _value(parts, found, outer or {})
            if value is not None:
                found[name] = value
    return found
