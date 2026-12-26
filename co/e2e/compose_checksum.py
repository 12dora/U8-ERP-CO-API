"""组合回滚证明（--compose-negative）与链路负例的受控表校验和查询。

仅针对 compose/fail 返回的 written_tables（schema.table 列表）执行，经会话 SQL 通道（带 sqlguard 守卫）查询：
1. 先按 sys.partitions 读行数，区分可校验表、在库中未找到的表与超过行上限（默认 2,000,000）的大表；
2. 再对可校验表取 COUNT_BIG(*) 与 CHECKSUM_AGG(BINARY_CHECKSUM(*))，对比两次快照是否完全一致。

已知限制：BINARY_CHECKSUM(*) 忽略 text/ntext/image/xml 列，CHECKSUM_AGG 理论上可能发生哈希抵消；
行数 COUNT_BIG(*) 可稳定捕获任何新增/删除残留。
"""

from __future__ import annotations

import re
from collections.abc import Callable, Mapping, Sequence
from typing import NamedTuple

from co.e2e.casespec.assertutil import sql_cells

DEFAULT_ROW_CAP = 2_000_000
_CHUNK_SIZE = 20
_IDENT = re.compile(r"^[A-Za-z_][A-Za-z0-9_]{0,127}\Z")
SqlExec = Callable[[str, str], str]


class TableSelection(NamedTuple):
    """按 sys.partitions 核对后的表分类：可校验表、库中未找到的表、超行上限的表。"""

    bounded: list[tuple[str, str]]
    missing: list[str]
    over_cap: list[str]


def parse_table_name(raw: object) -> tuple[str, str]:
    """校验并拆分 schema.table；拒绝非法标识符和三段名。"""
    if not isinstance(raw, str):
        raise ValueError("表名必须是字符串")
    parts = [part.strip() for part in raw.strip().split(".")]
    if len(parts) != 2 or not all(_IDENT.fullmatch(part) for part in parts):
        raise ValueError("表名不合法：" + raw[:80])
    return parts[0], parts[1]


def dedup_tables(raw_tables: Sequence[object]) -> list[tuple[str, str]]:
    """校验、去重（按大小写不敏感）并保持出现顺序。"""
    seen: set[tuple[str, str]] = set()
    out: list[tuple[str, str]] = []
    for raw in raw_tables:
        pair = parse_table_name(raw)
        key = (pair[0].lower(), pair[1].lower())
        if key not in seen:
            seen.add(key)
            out.append(pair)
    return out


def row_counts_sql(tables: Sequence[tuple[str, str]]) -> str:
    """只查指定表在 sys.partitions 的近似行数，不扫描大表。"""
    if not tables:
        raise ValueError("表清单为空")
    ids = ", ".join(f"OBJECT_ID(N'[{schema}].[{name}]')" for schema, name in tables)
    # 按 object_id 取表再逐表汇总分区行数；按名字拼 OR 条件连接系统视图要一两秒。
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + s.name + N'.' + t.name + N'|' + CONVERT(varchar(30), c.n) AS v\n"
        "FROM sys.tables AS t\n"
        "INNER JOIN sys.schemas AS s ON s.schema_id = t.schema_id\n"
        "CROSS APPLY (SELECT SUM(p.rows) AS n FROM sys.partitions AS p\n"
        "  WHERE p.object_id = t.object_id AND p.index_id IN (0, 1)) AS c\n"
        f"WHERE t.object_id IN ({ids})\n"
        "ORDER BY s.name, t.name;\n"
    )


def checksums_sql(tables: Sequence[tuple[str, str]]) -> str:
    """对指定表做有界行数 + CHECKSUM_AGG(BINARY_CHECKSUM(*)) 查询，不走动态 SQL。"""
    if not tables:
        raise ValueError("表清单为空")
    selects = [
        (
            f"SELECT N'ROW:{schema}.{name}|' + CONVERT(varchar(30), COUNT_BIG(*)) + N'|' "
            f"+ ISNULL(CONVERT(varchar(20), CHECKSUM_AGG(BINARY_CHECKSUM(*))), N'') AS v "
            f"FROM [{schema}].[{name}]"
        )
        for schema, name in tables
    ]
    return "SET NOCOUNT ON;\n" + "\nUNION ALL\n".join(selects) + ";\n"


def parse_counts(output: str) -> dict[str, int]:
    """解析 row_counts_sql 输出 → {schema.table(lower): rows}。"""
    counts: dict[str, int] = {}
    for cell in sql_cells(output):
        name, sep, raw = cell.partition("|")
        if sep and raw.strip().isdigit():
            counts[name.strip().lower()] = int(raw.strip())
    return counts


def parse_checksums(output: str) -> dict[str, tuple[int, str]]:
    """解析 checksums_sql 输出 → {schema.table: (rows, checksum_text)}。"""
    result: dict[str, tuple[int, str]] = {}
    for cell in sql_cells(output):
        parts = cell.split("|")
        if len(parts) != 3 or not parts[1].strip().isdigit():
            raise ValueError("校验和回读无法解析：" + cell[:80])
        result[parts[0].strip()] = (int(parts[1].strip()), parts[2].strip())
    return result


def select_tables(
    sql_exec: SqlExec,
    raw_tables: Sequence[object],
    row_cap: int = DEFAULT_ROW_CAP,
) -> TableSelection:
    """核对表存在性与行上限，返回 TableSelection(bounded, missing, over_cap)。"""
    parsed = dedup_tables(raw_tables)
    if not parsed:
        return TableSelection([], [], [])
    counts = parse_counts(sql_exec(row_counts_sql(parsed), "compose-rows"))
    bounded: list[tuple[str, str]] = []
    missing: list[str] = []
    over_cap: list[str] = []
    for schema, name in parsed:
        label = f"{schema}.{name}"
        rows = counts.get(label.lower())
        if rows is None:
            missing.append(label)
        elif rows > row_cap:
            over_cap.append(f"{label}（{rows} 行 > 上限 {row_cap}）")
        else:
            bounded.append((schema, name))
    return TableSelection(bounded, missing, over_cap)


def snapshot_tables(
    sql_exec: SqlExec,
    tables: Sequence[tuple[str, str]],
    label: str,
) -> dict[str, tuple[int, str]]:
    """分批取指定表的行数与校验和。"""
    snap: dict[str, tuple[int, str]] = {}
    for start in range(0, len(tables), _CHUNK_SIZE):
        chunk = tables[start : start + _CHUNK_SIZE]
        snap.update(parse_checksums(sql_exec(checksums_sql(chunk), label)))
    return snap


def diff_snapshots(
    before: Mapping[str, tuple[int, str]],
    after: Mapping[str, tuple[int, str]],
) -> list[str]:
    """比较前后两次表校验和，返回不一致的表说明列表（空列表表示完全一致）。"""
    leaks: list[str] = []
    for table in sorted(set(before) | set(after)):
        if table not in before:
            leaks.append(f"{table} 仅出现在回滚后")
        elif table not in after:
            leaks.append(f"{table} 仅出现在回滚前")
        elif before[table] != after[table]:
            r0, c0 = before[table]
            r1, c1 = after[table]
            leaks.append(f"{table} 行数 {r0}->{r1} 校验 {c0 or 'NULL'}->{c1 or 'NULL'}")
    return leaks
