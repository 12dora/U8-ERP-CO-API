"""整行快照 SQL：一行一列输出 ``ROW:标签<TAB>行键<TAB>列名<TAB>值``，NULL 为 nil 标记，不在明文名单里的列给 ``h:`` + SHA-256。

每张表先存进 XML 变量再拆列：放在子查询里时，SQL Server 每取一个值都重新生成一次整行 XML，慢数倍。
"""

from __future__ import annotations

from collections.abc import Collection
from dataclasses import dataclass

_NAME = "m.value(N'local-name(.)', N'nvarchar(128)')"
_TEXT = "REPLACE(REPLACE(REPLACE(m.value(N'.', N'nvarchar(200)'), NCHAR(9), N'\\t'), NCHAR(13), N'\\r'), NCHAR(10), N'\\n')"


@dataclass(frozen=True)
class RowPart:
    """一张表的一组行：输出标签、表、主键列、筛选条件（表别名 t）。"""

    tag: str
    table: str
    key: str
    where: str


def _declare(at: int, part: RowPart) -> str:
    return (
        f"DECLARE @x{at} xml = (SELECT t.{part.key} AS rowkey, t.* FROM dbo.{part.table} AS t WHERE {part.where} "
        f"ORDER BY t.{part.key} FOR XML RAW(N'r'), ELEMENTS XSINIL, TYPE);\n"
    )


def _select(at: int, part: RowPart, names: str, nil: str) -> str:
    return (
        f"SELECT N'ROW:{part.tag}' + NCHAR(9) + n.value(N'(rowkey)[1]', N'nvarchar(40)') + NCHAR(9) + {_NAME} + NCHAR(9) + CASE\n"
        f"  WHEN m.value(N'(@*:nil)[1]', N'nvarchar(5)') = N'true' THEN N'{nil}'\n"
        f"  WHEN LOWER({_NAME}) IN ({names}) THEN {_TEXT}\n"
        "  ELSE N'h:' + CONVERT(nvarchar(64), HASHBYTES('SHA2_256', m.value(N'.', N'nvarchar(max)')), 2)\n"
        "END AS v\n"
        f"FROM (SELECT @x{at} AS x) AS s\n"
        "CROSS APPLY x.nodes(N'/r') AS q(n)\n"
        "CROSS APPLY n.nodes(N'*') AS c(m)\n"
        f"WHERE {_NAME} <> N'rowkey'"
    )


def rows_snapshot_sql(parts: Collection[RowPart], plain: Collection[str], nil: str) -> str:
    """plain：给原值的列名；其余列只给哈希。"""
    names = ", ".join(f"N'{name.lower()}'" for name in plain)
    numbered = list(enumerate(parts, 1))
    return (
        "SET NOCOUNT ON;\nSET QUOTED_IDENTIFIER ON;\n"
        + "".join(_declare(at, part) for at, part in numbered)
        + "\nUNION ALL\n".join(_select(at, part, names, nil) for at, part in numbered)
        + ";\n"
    )
