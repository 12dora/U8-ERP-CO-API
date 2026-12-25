"""SQL 门禁：.sql 脚本。按 GO 分批，sqlcmd 变量 $(x) 当空位，: 开头的指令行去掉。"""

from __future__ import annotations

import re

from parts import Hole, Lit, Program, Sql, guards_of

_GO = re.compile(r"^[ \t]*GO[ \t]*(?:--[^\n]*)?$", re.I | re.M)
_SQLCMD = re.compile(r"^[ \t]*:[A-Za-z][^\n]*$", re.M)
_VARIABLE = re.compile(r"\$\((\w+)\)")


def read(files: dict[str, str]) -> Program:
    program = Program()
    for path, raw in files.items():
        text = _SQLCMD.sub(lambda m: " " * len(m.group()), raw)
        program.guards[path] = guards_of(text)
        at = 0
        for match in [*_GO.finditer(text), None]:
            end = match.start() if match else len(text)
            if text[at:end].strip():
                program.found.append(_batch(path, text, at, end))
            at = match.end() if match else end
    return program


def _batch(path: str, text: str, at: int, stop: int) -> Sql:
    parts: list = []
    first = text.count("\n", 0, at) + 1
    for match in [*_VARIABLE.finditer(text, at, stop), None]:
        end = match.start() if match else stop
        if end > at:
            parts.append(Lit(text[at:end], path, text.count("\n", 0, at) + 1, at, True))
        if match:
            parts.append(Hole(match.group(1)))
            at = match.end()
    return Sql(parts, path, first, path, True)
