#!/usr/bin/env python3
"""生成桥兼容性自检的引用清单 co/bridge/res/compat-refs.txt。

从 co/bridge/src/*.cs 的字符串常量和 co/bridge/sql/**/*.sql（去掉注释）里取出 ASCII 标识符
（[A-Za-z_][A-Za-z0-9_]{2,}，含方括号里、dbo.X、UFSystem..X 里的），去掉 SQL 关键字和内置函数，
按不区分大小写排序、去重，一行一个，LF 换行。桥只保留在被探测的库里真实存在的对象，多收的名字无害。
不可能是库对象的常量不收：自检源码（*SelfTest*.cs）、审计事件名（AuditEvent.Write 的第一个参数）、字典键（["…"]）、
ProgID 与 .NET 类型名（三段以上的点号名字）、连字符的功能键、.sql 里带空格的字符串常量（提示消息）；
只在 SQL 里当过列别名（AS 之后或右括号之后）的名字也不收。

用法: python3 scripts/gen-compat-refs.py          重新生成
      python3 scripts/gen-compat-refs.py --check  与仓库里的文件逐字节比较，不同则退出码 1
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
BRIDGE = ROOT / "co" / "bridge"
OUT = BRIDGE / "res" / "compat-refs.txt"

_TOKEN = re.compile(r"[A-Za-z0-9_]+")
_IDENT = re.compile(r"[A-Za-z_][A-Za-z0-9_]{2,}\Z")
_SQL_LINE_COMMENT = re.compile(r"--[^\n]*")
_SQL_BLOCK_COMMENT = re.compile(r"/\*.*?\*/", re.S)

# SQL 关键字、数据类型和内置函数（大写）。它们不是库里的对象，留着只会让清单变长。
STOP = frozenset(
    """
    ABS ADD ALL ALTER AND ANY APPLY ASC AUTHORIZATION AVG BEGIN BETWEEN BIGINT BINARY BIT BREAK BULK BY CASCADE CASE
    CAST CATCH CEILING CHAR CHARINDEX CHECK CLOSE CLUSTERED COALESCE COLLATE COLUMN COMMIT COMMITTED CONSTRAINT
    CONTINUE CONVERT COUNT COUNT_BIG CREATE CROSS CURRENT CURRENT_TIMESTAMP CURSOR DATABASE DATALENGTH DATE DATEADD
    DATEDIFF DATENAME DATEPART DATETIME DATETIME2 DAY DEALLOCATE DECIMAL DECLARE DEFAULT DELETE DENSE_RANK DESC
    DISTINCT DROP ELSE END ERROR_LINE ERROR_MESSAGE ERROR_NUMBER ERROR_PROCEDURE ERROR_SEVERITY ERROR_STATE ESCAPE
    EXCEPT EXEC EXECUTE EXISTS FETCH FLOAT FLOOR FOR FOREIGN FROM FULL FUNCTION GETDATE GOTO GRANT GROUP HAVING
    HOLDLOCK IDENTITY IDENTITY_INSERT INDEX INNER INSERT INT INTERSECT INTO ISNULL ISNUMERIC ISOLATION JOIN KEY LEFT
    LEN LEVEL LIKE LOWER LTRIM MAX MERGE MIN MONEY MONTH NCHAR NEWID NEXT NOCOUNT NOLOCK NONCLUSTERED NOT NTEXT NULL
    NULLIF NUMERIC NVARCHAR OBJECT_ID OFF OFFSET ONLY OPEN OPTION ORDER OUT OUTER OUTPUT OVER PARTITION PRIMARY PRINT
    PROC PROCEDURE RAISERROR RANK READ READPAST REAL REFERENCES REPLACE RETURN RETURNS REVERSE RIGHT ROLLBACK ROUND
    ROW ROWCOUNT ROWLOCK ROWS ROW_NUMBER RTRIM SAVE SCHEMA SCOPE_IDENTITY SELECT SERIALIZABLE SET SIGN SMALLDATETIME
    SMALLINT SMALLMONEY SPACE STR STUFF SUBSTRING SUM SYSNAME TABLE TABLOCK TABLOCKX TEXT THEN THROW TIES TIME TINYINT
    TOP TRAN TRANSACTION TRIGGER TRUNCATE TRY TYPE UNCOMMITTED UNION UNIQUE UNIQUEIDENTIFIER UPDATE UPDLOCK UPPER USE
    VALUES VARBINARY VARCHAR VIEW WHEN WHERE WHILE WITH XACT_ABORT XACT_STATE XLOCK XML YEAR
    """.split()
)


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


_EVENT_CALL = re.compile(r"AuditEvent\.Write\(\s*\Z")
_DOTTED = re.compile(r"[A-Za-z_]\w*(?:\.[A-Za-z_]\w*){2,}\Z")
_KEBAB = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)+\Z")
_SQL_STRING = re.compile(r"N?'(?:[^']|'')*'")


def _not_object(text: str, start: int, end: int, body: str) -> bool:
    """这个常量不可能是库对象名：审计事件名、字典键、ProgID / .NET 类型名。"""
    before = text[max(0, start - 40):start]
    if _EVENT_CALL.search(before) or _DOTTED.match(body) or _KEBAB.match(body):
        return True
    return before.endswith("[") and text[end:end + 1] == "]"


def cs_literals(text: str) -> list[str]:
    """C# 源码里可能含库对象名的字符串常量的内容（跳过注释、字符常量和 _not_object 判定的常量）。"""
    found = []
    i = 0
    while i < len(text):
        after = _skip_comment(text, i)
        if after != i:
            i = after
            continue
        ch = text[i]
        if ch == "@" and text.startswith('@"', i):
            start = i
            body, i = _read_verbatim(text, i)
            if not _not_object(text, start, i, body):
                found.append(body)
        elif ch == '"':
            start = i
            body, i = _read_regular(text, i)
            if not _not_object(text, start, i, body):
                found.append(body)
        elif ch == "'":
            i = _skip_char(text, i)
        else:
            i += 1
    return found


def sql_text(text: str) -> str:
    """.sql 文件去掉 -- 与 /* */ 注释、以及带空格的字符串常量（提示消息）后的文本。"""
    text = _SQL_LINE_COMMENT.sub(" ", _SQL_BLOCK_COMMENT.sub(" ", text))
    return _SQL_STRING.sub(lambda m: " " if any(c.isspace() for c in m.group(0)) else m.group(0), text)


def _alias(chunk: str, start: int, prev: str) -> bool:
    """这个位置的名字是列别名：前一个词是 AS，或紧跟在右括号之后（隐式别名，如 CONVERT(...) d）。"""
    return prev.upper() == "AS" or chunk[:start].rstrip().endswith(")")


def identifiers(chunks: list[str]) -> set[str]:
    """chunks 里的标识符；只当过列别名、从没在 SQL 里以别的身份出现的名字除外（单独成句的常量不算 SQL 里的出现）。"""
    used, aliases = set(), set()
    for chunk in chunks:
        alone = _IDENT.match(chunk.strip()) is not None
        prev = ""
        for match in _TOKEN.finditer(chunk):
            token = match.group(0)
            if _IDENT.match(token) and token.upper() not in STOP:
                if _alias(chunk, match.start(), prev):
                    aliases.add(token.lower())
                else:
                    used.add((token, alone))
            prev = token
    in_sql = {name.lower() for name, alone in used if not alone}
    return {name for name, _ in used if name.lower() in in_sql or name.lower() not in aliases}


def collect(bridge: Path) -> list[str]:
    chunks: list[str] = []
    for path in sorted((bridge / "src").glob("*.cs")):
        if "SelfTest" in path.name:
            continue
        chunks.extend(cs_literals(path.read_text(encoding="utf-8-sig")))
    for path in sorted((bridge / "sql").rglob("*.sql")):
        chunks.append(sql_text(path.read_text(encoding="utf-8-sig")))
    names = identifiers(chunks)
    # 大小写不同的写法只留一个（序号最小的那个），按不区分大小写排序。
    chosen: dict[str, str] = {}
    for name in sorted(names):
        chosen.setdefault(name.lower(), name)
    return [chosen[key] for key in sorted(chosen)]


def render(bridge: Path) -> bytes:
    return ("\n".join(collect(bridge)) + "\n").encode("ascii")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="生成 co/bridge/res/compat-refs.txt")
    parser.add_argument("--check", action="store_true", help="只比较，不写文件")
    args = parser.parse_args(argv)
    data = render(BRIDGE)
    if args.check:
        current = OUT.read_bytes() if OUT.is_file() else b""
        if current != data:
            sys.stderr.write("co/bridge/res/compat-refs.txt 已过期：运行 python3 scripts/gen-compat-refs.py\n")
            return 1
        return 0
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_bytes(data)
    print("已生成 " + OUT.relative_to(ROOT).as_posix() + "（" + str(data.count(b"\n")) + " 个标识符）")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
