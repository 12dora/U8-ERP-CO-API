#!/usr/bin/env python3
"""生成桥兼容性自检的引用清单 co/bridge/res/compat-refs.txt。

只收被桥的 SQL 引用的数据库对象名（表、视图、存储过程、函数），不收列名、别名等其他标识符。SQL 来自
co/bridge/src/*.cs 的字符串常量（相邻的 "…" + "…" 先拼成一个再扫描）和 co/bridge/sql/**/*.sql（去掉注释）。
对象名取自对象位置：FROM / JOIN / INTO / UPDATE / DELETE / MERGE / USING / EXEC(UTE) / APPLY 之后（含 FROM a x, b y
这样的逗号清单和 WITH (NOLOCK) 提示）、TRUNCATE|DROP|ALTER|CREATE TABLE 之后、OBJECT_ID('…') 的字符串、dbo.fn( 形式的函数调用；
[name]、dbo.X、db..X、UFSystem..X 都只留最后一段对象名。临时表（#x）、表变量（@t）、CTE 名（WITH x AS ( / , x AS (）、
UPDATE/DELETE 的表别名、派生表、sys.* 与 INFORMATION_SCHEMA、sp_/xp_ 系统过程不收。CTE 名只在定义它的那个文件内排除。
桥只保留在被探测的库里真实存在的对象（探测目录视图 sys.objects 的 U/V/P/FN/IF/TF），多收的名字无害，所以宁可多收也不漏。
去掉 SQL 关键字和内置函数后按不区分大小写排序、去重，一行一个，LF 换行。
不扫的来源：自检源码（*SelfTest*.cs）、.sql 里带空格的字符串常量（提示消息）；单独成句的常量（审计事件名、字典键、
ProgID、.NET 类型名等）不在对象位置，自然不收。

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


_SQL_STRING = re.compile(r"N?'(?:[^']|'')*'")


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


def sql_text(text: str) -> str:
    """.sql 文件去掉 -- 与 /* */ 注释、以及带空格的字符串常量（提示消息）后的文本。"""
    text = _SQL_LINE_COMMENT.sub(" ", _SQL_BLOCK_COMMENT.sub(" ", text))
    return _SQL_STRING.sub(lambda m: " " if any(c.isspace() for c in m.group(0)) else m.group(0), text)


_PART = r"(?:\[[^\]\s]+\]|[#@]*\w+)"
_REF = re.compile(r"((?:" + _PART + r"?\s*\.){0,3}\s*)(" + _PART + r")(?!\s*\.)")
_WORD = re.compile(r"\s*(\w+)")
_KEYWORD = re.compile(
    r"\b(FROM|JOIN|INTO|UPDATE|DELETE|MERGE|USING|EXEC|EXECUTE|APPLY|(?:TRUNCATE|DROP|ALTER|CREATE)\s+TABLE)\b", re.I
)
_OBJECT_ID = re.compile(r"\bOBJECT_ID\s*\(\s*N?'([^']*)'", re.I)
_DBO_CALL = re.compile(r"\[?\bdbo\]?\s*\.\s*\[?(\w+)\]?\s*\(", re.I)
_CTE = re.compile(r"(?:\bWITH|,)\s*\[?(\w+)\]?\s*(?:\([^()]*\))?\s*AS\s*\(", re.I)
_PLACEHOLDER = re.compile(r"\{\d+\}")
_SKIP_SCHEMAS = frozenset({"sys", "information_schema", "tempdb"})
# 紧跟在表名后面、不是别名的词（子句关键字等，补充 STOP；USING 不排除的话 MERGE x USING 里会被当成别名，目标表漏收）。
_CLAUSE = frozenset(
    "ON OR IN IS AS NO BY SELECT SET WHERE GROUP ORDER HAVING UNION WITH VALUES OUTPUT OPTION USING".split()
)


def _bare(part: str) -> str:
    return part[1:-1] if part.startswith("[") and part.endswith("]") else part


def _object(prefix: str, name: str) -> str | None:
    """一个对象名（前缀 db. / dbo. / db..，名字）合格时返回它的最后一段，否则 None：临时表、表变量、系统目录、关键字不算。"""
    name = _bare(name)
    if name[:1] in "#@_" or not _IDENT.match(name) or name.upper() in STOP:
        return None
    if name[:3].lower() in ("sp_", "xp_") or any(_bare(p.strip()).lower() in _SKIP_SCHEMAS for p in prefix.split(".")):
        return None
    return name


def _skip_parens(text: str, i: int) -> int:
    """i 指向左括号：返回配对右括号之后的位置（括号不配对返回文本末尾）。"""
    depth = 0
    for j in range(i, len(text)):
        if text[j] == "(":
            depth += 1
        elif text[j] == ")":
            depth -= 1
            if depth == 0:
                return j + 1
    return len(text)


def _skip_ws(text: str, i: int) -> int:
    while i < len(text) and text[i].isspace():
        i += 1
    return i


def _table_ref(text: str, i: int, listed: bool, aliases: set[str]) -> tuple[list[str], int]:
    """从 i 起读一个对象引用（listed 时连逗号清单一起读）：返回对象名和结束位置。别名记进 aliases。"""
    names: list[str] = []
    while True:
        i = _skip_ws(text, i)
        if text.startswith("(", i):  # 派生表：里面的 FROM 由外层循环单独扫
            i = _skip_parens(text, i)
        else:
            match = _REF.match(text, i)
            if match is None:
                return names, i
            prefix, part = match.group(1), match.group(2)
            i = match.end()
            call = i < len(text) and text[i] == "("
            name = _object(prefix, part)
            if name is not None and not (call and not prefix.strip()):  # 无架构的 name( 是内置表函数
                names.append(name)
            j = _skip_ws(text, i)
            if text.startswith("(", j):  # fn(参数) 或 (NOLOCK) 提示
                i = _skip_parens(text, j)
        if not listed:
            return names, i
        i = _alias_and_hints(text, i, aliases)
        j = _skip_ws(text, i)
        if not text.startswith(",", j):
            return names, i
        i = j + 1


def _alias_and_hints(text: str, i: int, aliases: set[str]) -> int:
    """表引用之后的 [AS] 别名 和 WITH (…) 提示；别名记进 aliases，返回之后的位置。"""
    for _ in range(2):
        match = _WORD.match(text, i)
        if match is None:
            break
        word = match.group(1)
        if word.upper() == "AS":
            i = match.end()
            match = _WORD.match(text, i)
            if match is None:
                break
            aliases.add(match.group(1).lower())
            i = match.end()
        elif word.upper() == "WITH":
            j = _skip_ws(text, match.end())
            if not text.startswith("(", j):
                break
            i = _skip_parens(text, j)
        elif word.upper() in STOP or word.upper() in _CLAUSE:
            break
        else:
            aliases.add(word.lower())
            i = match.end()
        j = _skip_ws(text, i)
        if text.startswith("(", j) and _WORD.match(text, i) is None:
            i = _skip_parens(text, j)
    return i


def _target_follows(word: str, text: str, i: int, written: str) -> bool:
    """UPDATE x 之后要接 SET，DELETE x 之后要接 WHERE / FROM / OUTPUT / 分号（DELETE 写成大写时文本末尾也行），MERGE x 之后要接 USING；
    不满足的是普通文字里的词（如 "create update delete verify"）。"""
    nxt = _WORD.match(text, i)
    follow = nxt.group(1).upper() if nxt else ""
    if word == "UPDATE":
        return follow == "SET"
    if word == "MERGE":
        return follow in ("USING", "WITH")
    if follow in ("WHERE", "FROM", "OUTPUT", "OPTION"):
        return True
    rest = text[i:].strip()
    return rest.startswith(";") or (rest == "" and written == "DELETE")


def scan_chunk(chunk: str) -> tuple[set[str], set[str]]:
    """一段 SQL 文本里的库对象名（表、视图、存储过程、函数）和 CTE 名；规则见模块说明。"""
    text = _PLACEHOLDER.sub("", chunk)
    ctes = {m.group(1).lower() for m in _CTE.finditer(text)}
    found: list[str] = []
    aliases: set[str] = set()
    targets: list[tuple[str, str]] = []  # UPDATE / DELETE 的目标：别名要等整段读完才知道
    for match in _KEYWORD.finditer(text):
        word = match.group(1).upper()
        if word.endswith("TABLE"):
            names, _ = _table_ref(text, match.end(), False, aliases)
            found.extend(names)
        elif word in ("FROM", "JOIN", "APPLY", "INTO", "USING"):
            names, _ = _table_ref(text, match.end(), word == "FROM", aliases)
            found.extend(names)
        elif word in ("UPDATE", "DELETE", "MERGE"):
            nxt = _WORD.match(text, match.end())
            if nxt is not None and nxt.group(1).upper() in ("FROM", "INTO"):
                continue  # DELETE FROM x / MERGE INTO x：由 FROM / INTO 处理
            names, end = _table_ref(text, match.end(), False, aliases)
            if names and _target_follows(word, text, _alias_and_hints(text, end, set()), match.group(1)):
                ref = _REF.match(text, _skip_ws(text, match.end()))
                single = ref is not None and not ref.group(1).strip()
                targets.append((names[0], names[0].lower() if single else ""))
        else:  # EXEC / EXECUTE
            i = _skip_ws(text, match.end())
            var = re.compile(r"@\w+\s*=").match(text, i)
            if var is not None:
                i = var.end()
            names, _ = _table_ref(text, i, False, aliases)
            found.extend(names)
    for name, bare in targets:
        if not bare or bare not in aliases:
            found.append(name)
    for match in _OBJECT_ID.finditer(text):
        parts = match.group(1).split(".")
        name = _object(".".join(parts[:-1]), parts[-1])
        if name is not None:
            found.append(name)
    for match in _DBO_CALL.finditer(text):
        name = _object("dbo.", match.group(1))
        if name is not None:
            found.append(name)
    return set(found), ctes


def identifiers(chunks: list[str]) -> set[str]:
    """一个文件的 chunks 里的库对象名（并集）。CTE 常在一个常量里定义、在另一个常量里使用，所以 CTE 名对这些 chunks 一起排除；
    调用方按文件分别调用，一个文件里的 CTE 名不会挡掉别的文件里的同名表。"""
    names: set[str] = set()
    ctes: set[str] = set()
    for chunk in chunks:
        found, defined = scan_chunk(chunk)
        names |= found
        ctes |= defined
    return {name for name in names if name.lower() not in ctes}


# 拼接进 SQL 的表名 / 视图名单列在 scripts/compat-extra-objects.txt（说明见文件开头）。
EXTRA_FILE = Path(__file__).resolve().with_name("compat-extra-objects.txt")
_EXTRA_LINES = EXTRA_FILE.read_text(encoding="utf-8").splitlines()
EXTRA_OBJECTS = tuple(name for line in _EXTRA_LINES if not line.lstrip().startswith("#") for name in line.split())


def collect(bridge: Path, extras: tuple[str, ...] | list[str] = EXTRA_OBJECTS) -> list[str]:
    names = set(extras)
    for path in sorted((bridge / "src").glob("*.cs")):
        if "SelfTest" in path.name:
            continue
        names |= identifiers(cs_literals(path.read_text(encoding="utf-8-sig")))
    for path in sorted((bridge / "sql").rglob("*.sql")):
        names |= identifiers([sql_text(path.read_text(encoding="utf-8-sig"))])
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
