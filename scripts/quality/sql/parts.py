"""SQL 门禁：一段 SQL 文本的表示，以及判断一个字符串常量是不是 SQL。read_cs.py、read_py.py、read_sql.py 都产出这里的 Sql。"""

from __future__ import annotations

import re
from dataclasses import dataclass, field

# 拼接里最多换几种读法（条件表达式的各个分支轮流取）。
MAX_READINGS = 4

_QUOTED = re.compile(r"N?'(?:[^']|'')*'")
_CJK = re.compile(r"[\u3400-\u9fff\uff00-\uffef]")
_SQL_TEXT = re.compile(
    r"\bselect\s+[\w'(@\[*?]|\bupdate\s+\S+\s+(?:with\s*\(.*\)\s*)?set\b|\binsert\s+into\s|\bdelete\s+(?:from\s|\w+\s+(?:from|where)\b|top\b)"
    r"|\bfrom\s+[\w\[#.]+(?:\s+\w+)?\s+(?:where|join|inner|left|with)\b|\bjoin\s+[\w\[#.]+\s|\bwhere\s+[\w.\[\]]+\s*(?:=|<|>|in\b|is\b|like\b)"
    r"|\b(?:and|or|on)\s+\(?(?:isnull\(|[\w.\[\]]+\s*(?:[=<>]|\bin\s*\(|\blike\s|\bis\s+(?:not\s+)?null\b|\bbetween\s))"
    r"|\b(?:order|group|partition)\s+by\s+\w|\bexec\s+\w+\s+[@N'?]|\b(?:isnull|convert|cast|coalesce|nullif)\s*\(.*[,\s].*|\bdeclare\s+@"
    r"|\b(?:create|drop|alter)\s+table\s|\bmerge\s.*\busing\s",
    re.I | re.S,
)
_WORDS = re.compile(r"[\w\s]+")
_FIRST = re.compile(r"\s*(?:select|from|join|left|inner|cross|where|and|or|on|order|group|update|delete|insert|exec|union|set|as)\b", re.I)
_GUARD = re.compile(r"\bsys\.?(?:objects|tables)\s+(?:(?:AS\s+)?\w+\s+)?WHERE\s+(?:\w+\.)?\[?name\]?\s*=\s*N?'([^']+)'"
                    r"|OBJECT_ID\s*\(\s*N?'([^']+)'|COL_LENGTH\s*\(\s*N?'([^']+)'\s*,\s*N?'([^']+)'", re.I)

# FROM / JOIN / APPLY 后面的来源或右括号之后的名字；来源（表、CTE）的名字本身也可以当别名用。
_SOURCE = re.compile(r"\b(?:from|join)\s+(?:dbo\.)?([A-Za-z]\w*)", re.I)
_ALIAS = re.compile(r"(?:\b(?:from|join|apply|update|into)\s+[\w.\[\]{}#]+\s+(?:as\s+)?|\)\s*(?:as\s+)?|\bas\s+|\A\s+(?=\w+\s+(?:on|where|join|left|inner|with)\b))"
                    r"([A-Za-z]\w{0,15})\b(?!\s*\.)", re.I)


def looks_sql(text: str) -> bool:
    """这个常量是不是 SQL（语句或片段）。带中文正文的是提示语；只有单词、又不以关键字开头的是说明文字。"""
    if len(text) < 7 or _WORDS.fullmatch(text) and not _FIRST.match(text):
        return False
    return _SQL_TEXT.search(text) is not None and not _CJK.search(_QUOTED.sub("''", text))


def aliases_of(strings: list[str]) -> set[str]:
    """表来源后面的别名，以及单独成一个字符串、可能作为别名传给拼接函数的短名字（前面加单引号以示区别）。"""
    names = {"'" + text.strip() for text in strings if len(text) <= 8 and text.strip().isidentifier()}
    return names.union(*(_ALIAS.findall(text) + _SOURCE.findall(text) for text in strings if " " in text))


def guards_of(text: str) -> set[str]:
    """OBJECT_ID / COL_LENGTH / sysobjects 条件里提到的对象和列：同一文件里先查有没有再用，快照没有它们不算错。"""
    return {group.split(".")[-1].strip("[]") for match in _GUARD.finditer(text) for group in match.groups() if group}


@dataclass(frozen=True)
class Lit:
    """一个字符串常量（或其中一段）。lines 为真时文本里的换行就是源码里的换行。"""

    text: str
    path: str
    line: int
    uid: int
    lines: bool = False


@dataclass(frozen=True)
class Hole:
    """拼接里不是常量的部分。label 相同的按同一个值处理；unsafe 表示值直接来自调用方的请求。"""

    label: str
    unsafe: bool = False


@dataclass
class Sql:
    """一段文本：常量和空位相间。group 是脏读规则的范围（C# 为类，其余为文件）。"""

    parts: list
    path: str
    line: int
    group: str
    script: bool = False

    def is_sql(self) -> bool:
        return self.script or any(isinstance(p, Lit) and looks_sql(p.text) for p in self.parts)

    def lits(self) -> list[Lit]:
        return [p for p in self.parts if isinstance(p, Lit)]


@dataclass
class Program:
    """一次收集的全部文本；guards：文件 → 先查有没有再用的名字；names：文件 → 出现过的别名；
    links：互相引用的文件，片段里的别名可能写在那里。"""

    found: list = field(default_factory=list)
    guards: dict = field(default_factory=dict)
    names: dict = field(default_factory=dict)
    links: dict = field(default_factory=dict)

    def add(self, other: Program) -> None:
        self.found += other.found
        for mine, more in ((self.guards, other.guards), (self.names, other.names), (self.links, other.links)):
            mine.update(more)

    def register(self, path: str, strings: list[str], links: set[str]) -> None:
        """登记一个文件：全部字符串常量，以及它引用的文件。"""
        self.names[path] = aliases_of(strings)
        for other in links - {path}:
            self.links.setdefault(path, set()).add(other)
            self.links.setdefault(other, set()).add(path)
