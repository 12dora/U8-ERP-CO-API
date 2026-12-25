"""SQL 门禁：C# 里的 SQL。

只读字符串表达式：常量、+ 拼接、string.Format / Concat、字符串常量字段、只赋值一次的局部变量，条件表达式的分支轮流取。
其余部分当空位。不跟踪分支、循环和方法调用。
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field

from compat_cs import tokens
from parts import MAX_READINGS, Hole, Lit, Program, Sql, guards_of, looks_sql

_OPEN, _CLOSE = {"(": ")", "[": "]", "{": "}"}, {")", "]", "}"}
# 表达式的边界：+ 和成员访问的点以外的标点，以及不能出现在操作数里的关键字。
_INSIDE = {"+", "."}
_WORDS = {"return", "case", "in", "out", "ref", "throw", "else", "yield", "is", "as", "await"}
_FORMAT = re.compile(r"\{\{|\}\}|\{(\d+)[^{}]*\}")
# 装着调用方请求的类型。
_REQUEST = re.compile(r"(?:Req|Ask|Request|Args|Query)\Z|\AWorkItem\Z")
# 作用在常量上时按原文读的方法：替换的记号写成 {名字}，由解析一侧当空位。
_KEEP = {"Replace", "Trim", "TrimEnd", "TrimStart", "ToString"}
_DEPTH = 12


@dataclass
class Source:
    """一个文件的记号。pair：开括号 → 对应闭括号的下标。"""

    path: str
    raw: str
    toks: list
    pair: dict = field(default_factory=dict)
    classes: list = field(default_factory=list)

    def __post_init__(self) -> None:
        stack: list = []
        for i, (kind, text, _, _) in enumerate(self.toks):
            if kind != "p":
                continue
            if text in _OPEN:
                stack.append(i)
            elif text in _CLOSE and stack:
                self.pair[stack.pop()] = i
        for i, (kind, text, _, _) in enumerate(self.toks[:-1]):
            if kind == "i" and text in ("class", "struct") and self.toks[i + 1][0] == "i":
                body = next((j for j in range(i + 2, len(self.toks)) if self.toks[j][:2] == ("p", "{")), None)
                if body in self.pair:
                    self.classes.append((body, self.pair[body], self.toks[i + 1][1]))

    def is_p(self, i: int, text: str) -> bool:
        return self.toks[i][0] == "p" and self.toks[i][1] == text

    def split(self, lo: int, hi: int, marks: set) -> list[tuple[int, int]]:
        """按同一层括号里的标点切开。"""
        out, start, i = [], lo, lo
        while i < hi:
            if self.toks[i][0] == "p":
                if i in self.pair:
                    i = self.pair[i]
                elif self.toks[i][1] in marks:
                    out.append((start, i))
                    start = i + 1
            i += 1
        return [*out, (start, hi)]

    def appends(self, lo: int, hi: int) -> bool:
        """这一段在本层里有 .Append( 调用。"""
        i = lo
        while i < hi:
            if self.is_p(i, "(") and self.toks[i - 1][1] == "Append" and self.is_p(i - 2, "."):
                return True
            i = self.pair.get(i, i) + 1
        return False

    def builds(self, start: int, end: int) -> bool:
        """end 处的分号之后紧接着又写同一个 StringBuilder：两句当一段读。"""
        toks = self.toks
        owner = toks[start - 2][1] if self.is_p(start - 1, "=") and toks[start][1] == "new" else toks[start][1]
        after = [t[1] for t in toks[end + 1:end + 4]]
        return self.is_p(end, ";") and after == [owner, ".", "Append"] and (toks[start][1] == "new" or self.appends(start, end))

    def text(self, lo: int, hi: int) -> str:
        return "".join(t[1] for t in self.toks[lo:hi])[:60]


@dataclass
class Scope:
    """表达式所在的位置：类名由内到外，局部变量和参数。"""

    src: Source
    classes: list
    values: dict = field(default_factory=dict)
    types: dict = field(default_factory=dict)


class Reader:
    """全部文件读入后逐个收集；字段按（类, 名）登记，跨文件解析。"""

    def __init__(self, sources: list[Source]) -> None:
        self.sources = sources
        self.fields: dict = {}
        self.texts: set = set()
        for src in sources:
            for i in range(1, len(src.toks) - 2):
                if src.toks[i][1] == "string" and src.toks[i - 1][1] in ("const", "readonly", "static") and src.is_p(i + 2, "="):
                    self.fields[(self.owners(src, i)[0], src.toks[i + 1][1])] = (src, i + 3)
                elif src.toks[i][1] == "string" and src.toks[i - 1][1] == "public" and src.toks[i + 2][1] in ("{", ";", "="):
                    self.texts.add(src.toks[i + 1][1])

    @staticmethod
    def owners(src: Source, at: int) -> list[str]:
        """由内到外包含这个位置的类名。"""
        return [name for lo, hi, name in sorted(src.classes, reverse=True) if lo < at < hi] or [""]

    # ---- 表达式 ----
    def expr(self, scope: Scope, lo: int, hi: int, pick: int, depth: int = 0) -> list:
        out: list = []
        for a, b in scope.src.split(lo, hi, {"+"}):
            out += self.operand(scope, a, b, pick, depth)
        return out

    def operand(self, scope: Scope, lo: int, hi: int, pick: int, depth: int) -> list:
        src = scope.src
        if hi <= lo:
            return []
        if depth > _DEPTH:
            return [Hole(src.text(lo, hi))]
        if src.pair.get(lo) == hi - 1 and src.is_p(lo, "("):
            return self.choice(scope, lo + 1, hi - 1, pick, depth)
        kind, text, uid, line = src.toks[lo]
        if hi == lo + 1 and kind in "sc":
            return [Lit(text, src.path, line, uid, src.raw[uid] == "@")] if text else []
        if all(t[0] == "i" or t[1] == "." for t in src.toks[lo:hi]):
            return self.named(scope, lo, hi, pick, depth)
        if src.appends(lo, hi):
            return self.chain(scope, lo, hi, pick, depth)
        return self.call(scope, lo, hi, pick, depth)

    def chain(self, scope: Scope, lo: int, hi: int, pick: int, depth: int) -> list:
        """StringBuilder 的初值和 .Append(…) 依次接起来；AppendFormat 等别的写入当空位。"""
        src, out, i = scope.src, [], lo
        while i < hi:
            if i in src.pair:
                name = src.toks[i - 1][1]
                if name in ("Append", "StringBuilder"):
                    out += self.choice(scope, i + 1, src.pair[i], pick, depth + 1)
                elif name not in _KEEP:
                    out.append(Hole(src.text(i - 1, src.pair[i])))
                i = src.pair[i]
            i += 1
        return out

    def choice(self, scope: Scope, lo: int, hi: int, pick: int, depth: int) -> list:
        """括号里：条件表达式取第 pick 个分支，否则照常读。"""
        src = scope.src
        parts = src.split(lo, hi, {"?", ":"})
        values = [part for part in parts if part[1] == hi or not src.is_p(part[1], "?")]
        lo, hi = values[pick % len(values)]
        return self.expr(scope, lo, hi, pick, depth + 1)

    def named(self, scope: Scope, lo: int, hi: int, pick: int, depth: int) -> list:
        """字段、局部变量；认不出的当空位。"""
        names = [t[1] for t in scope.src.toks[lo:hi] if t[0] == "i"]
        if len(names) == 1 and names[0] in scope.values:
            a, b = scope.values[names[0]]
            return self.choice(scope, a, b, pick, depth + 1)
        for owner in scope.classes if len(names) == 1 else names[-2:-1]:
            if (owner, names[-1]) in self.fields:
                src, start = self.fields[(owner, names[-1])]
                end = src.split(start, len(src.toks), {";"})[0][1]
                return self.choice(Scope(src, self.owners(src, start)), start, end, pick, depth + 1)
        unsafe = len(names) == 2 and names[-1] in self.texts and _REQUEST.search(scope.types.get(names[0], "")) is not None
        return [Hole(".".join(names), unsafe)]

    def call(self, scope: Scope, lo: int, hi: int, pick: int, depth: int) -> list:
        """string.Format、string.Concat、不改变语句结构的收尾调用；别的调用当空位。"""
        src = scope.src
        last = next((i for i in range(lo, hi) if src.pair.get(i) == hi - 1), None)
        name = src.text(lo, last) if last is not None else ""
        if last is not None and last - lo > 2 and src.is_p(last - 2, ".") and src.toks[last - 1][1] in _KEEP:
            return self.operand(scope, lo, last - 2, pick, depth + 1)
        if name.lower() not in ("string.format", "string.concat"):
            return [Hole(src.text(lo, hi))]
        args = [self.choice(scope, a, b, pick, depth + 1) for a, b in src.split(last + 1, hi - 1, {","})]
        if name.lower() == "string.concat":
            return [p for arg in args for p in arg]
        if not any(isinstance(p, Lit) for p in args[0]):
            args = args[1:]
        return [p for one in args[0] for p in (fill(one, args[1:]) if isinstance(one, Lit) else [one])] if args else [Hole(name)]

    # ---- 收集 ----
    def collect(self, src: Source) -> list[Sql]:
        found: list = []
        used: set = set()
        for scope, lo, hi in self.members(src):
            for a, b in self.runs(src, lo, hi):
                self.take(scope, (a, b), used, found)
        return found

    def take(self, scope: Scope, span: tuple, used: set, found: list) -> None:
        """一个表达式的各种读法。内层的常量已经在外层表达式里读过时跳过。"""
        src = scope.src
        own = {t[2] for t in src.toks[span[0]:span[1]] if t[0] == "s"}
        if own and own <= used:
            return
        seen = []
        for pick in range(MAX_READINGS):
            parts = self.expr(scope, *span, pick)
            if parts in seen:
                break
            seen.append(parts)
            sql = Sql(parts, src.path, src.toks[span[0]][3], src.path + " " + scope.classes[-1])
            if sql.is_sql():
                found.append(sql)
                used |= {p.uid for p in sql.lits() if p.path == src.path} & own

    def members(self, src: Source):
        """类的每个成员一个作用域；字段初值也算成员。"""
        for lo, hi, _ in src.classes:
            classes = self.owners(src, lo + 1)
            start, i = lo + 1, lo + 1
            while i < hi:
                if src.is_p(i, "{") or src.is_p(i, ";"):
                    end = src.pair.get(i, i)
                    if not any(t[1] in ("class", "struct", "enum") for t in src.toks[start:i] if t[0] == "i"):
                        yield self.scope(src, classes, start, end), start, end
                    i = start = end + 1
                    continue
                i = src.pair.get(i, i) + 1

    @staticmethod
    def scope(src: Source, classes: list, lo: int, hi: int) -> Scope:
        """只赋值一次的 string 局部变量按初值读；参数和局部变量记类型。"""
        scope, writes = Scope(src, classes), {}
        for i in range(lo, hi - 1):
            kind, text = src.toks[i][:2]
            if kind != "i":
                continue
            after = src.toks[i + 1]
            if after[1] in ("=", "+=") and after[0] == "p":
                writes[text] = writes.get(text, 0) + 1
                if src.toks[i - 1][1] in ("string", "var") and after[1] == "=":
                    scope.values[text] = (i + 2, src.split(i + 2, hi, {";"})[0][1])
            if after[0] == "i":
                scope.types[after[1]] = text
        scope.values = {n: s for n, s in scope.values.items() if writes[n] == 1 and any(t[0] == "s" for t in src.toks[s[0]:s[1]])}
        return scope

    def runs(self, src: Source, lo: int, hi: int):
        """每一层括号里被边界隔开、含有字符串或 + 的一段。外层先于内层。"""
        start, i, inner = lo, lo, []
        while i <= hi:
            kind, text = src.toks[i][:2] if i < hi else ("p", ";")
            block = text == "{" and kind == "p"
            if i in src.pair and i < hi and not block:
                inner.append((i + 1, src.pair[i]))
                i = src.pair[i] + 1
                continue
            if i < hi and src.builds(start, i):
                i += 1
                continue
            if block or kind == "p" and text not in _INSIDE or kind == "i" and text in _WORDS:
                if any(t[0] == "s" for t in src.toks[start:i]) or any(src.is_p(j, "+") for j in range(start, i)) or src.appends(start, i):
                    yield start, i
                for a, b in inner:
                    yield from self.runs(src, a, b)
                inner = []
                start = i + 1
            i += 1


def fill(form: Lit, args: list) -> list:
    """string.Format 的模板填上实参。"""
    out, at = [], 0
    for match in _FORMAT.finditer(form.text):
        out.append(cut(form, at, match.start()))
        at = match.end()
        if match.group(1) is None:
            out.append(Lit(match.group()[0], form.path, form.line, form.uid))
        else:
            number = int(match.group(1))
            out += args[number] if number < len(args) else [Hole(match.group())]
    out.append(cut(form, at, len(form.text)))
    return [p for p in out if isinstance(p, Hole) or p.text]


def cut(lit: Lit, lo: int, hi: int) -> Lit:
    """常量的一段；行号随之后移。"""
    return Lit(lit.text[lo:hi], lit.path, lit.line + (lit.text.count("\n", 0, lo) if lit.lines else 0), lit.uid, lit.lines)


def read(files: dict[str, str]) -> Program:
    """先读入全部文件（常量可能在别的文件），再逐个收集。"""
    sources = [Source(path, text, tokens(text)) for path, text in files.items()]
    reader = Reader(sources)
    program = Program()
    homes = {name: src.path for src in sources for _, _, name in src.classes}
    for src in sources:
        program.register(src.path, [t[1] for t in src.toks if t[0] == "s"], {homes[t[1]] for t in src.toks if t[0] == "i" and t[1] in homes})
        if any(looks_sql(t[1]) for t in src.toks if t[0] == "s"):
            program.guards[src.path] = guards_of(" ".join(t[1] for t in src.toks if t[0] == "s"))
            program.found += reader.collect(src)
    return program
