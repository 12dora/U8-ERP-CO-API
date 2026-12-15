"""把正式账套变化的设置数据行翻译成测试通道上的 SQL。纯函数，不连接服务器。

输入是桥的设置指纹路由 detail=1 返回的页（形状的唯一定义：桥 SettingsFingerprintRoute.DetailBody，
镜像在 co/client/tests/fixtures/settings_fingerprint_detail.json），一个部分可以有多页：

    {"part": "...", "table": "<表名>", "db": "data", "copyable": true,
     "replace": "scope" | "key" | "table",
     "columns": ["列", ...]   # 表的全部可读列，与 rows 同序
     "key": ["列", ...]       # 主键（或自然键）
     "scope": [{"column": "列", "values": [...]}, ...]   # 范围替换：先删这些列同时取这些值的行再插入
     "identity": "列" 或 ""   # 标识列，插入时需要 IDENTITY_INSERT
     "rows": [[值, ...], ...], "offset": 0, "limit": 500, "total": N, "has_more": false}

copyable 为 false（视图、自定义项列这类结构，或开户银行这类不外传的表）或表不在白名单（COPYABLE）里的部分无法复制，
返回问题说明，由调用方报「需人工同步」。字符串一律用 CAST(0x… AS NVARCHAR(MAX)) 写出：会话 SQL 守卫按文本拒绝若干单词，
公式和默认值里碰巧含这些词时不能因此整批被拒。
"""

from __future__ import annotations

import math
import re
from dataclasses import dataclass, field

# 小写表名 → (规范写法, 是否允许 replace=table 的整表替换)。开户银行只外传编码与停用标志，不是整行，不在这里。
COPYABLE: dict[str, tuple[str, bool]] = {
    "sa_voucherfieldconfig": ("sa_voucherfieldconfig", False),
    "sa_referfillconfig": ("SA_ReferFillConfig", False),
    "sa_vouchercellcheck": ("SA_VoucherCellCheck", False),
    "sa_fieldexch": ("SA_FieldExch", False),
    "voucheritems_base": ("voucheritems_base", False),
    "voucheritems_lang": ("voucheritems_lang", False),
    "vouchers": ("vouchers", False),
    "accinformation": ("AccInformation", False),
    "aa_agreement": ("AA_Agreement", True),
}
DATABASES = ("data", "meta")
REPLACE_MODES = ("scope", "key", "table")
# 一个批次（一次 session sql）的文本上限和每条 INSERT / DELETE 的行数。
BATCH_CHARS = 150_000
INSERT_ROWS = 100
INSERT_CHARS = 60_000
DELETE_KEYS = 50
IDENTITY_DELETES = 200
_IDENT = re.compile(r"^[A-Za-z_][A-Za-z0-9_]{0,63}\Z")


@dataclass
class Table:
    name: str
    db: str
    columns: list[str]
    rows: list[list] = field(default_factory=list)
    key: list[str] = field(default_factory=list)
    scope: list[dict] = field(default_factory=list)
    identity: str = ""
    replace: str = "scope"


def quote(name: object) -> str:
    if type(name) is not str or _IDENT.fullmatch(name) is None:
        raise ValueError("标识符不合法")
    return "[" + name + "]"


def literal(value: object) -> str:
    """JSON 值 → T-SQL 字面量。字符串走十六进制，不会被文本守卫或引号规则影响。"""
    if value is None:
        return "NULL"
    if isinstance(value, bool):
        return "1" if value else "0"
    if isinstance(value, int):
        return str(value)
    if isinstance(value, float):
        if not math.isfinite(value):
            raise ValueError("不支持的数值")
        return repr(value)
    if isinstance(value, str):
        if value == "":
            return "N''"
        return "CAST(0x" + value.encode("utf-16-le").hex().upper() + " AS NVARCHAR(MAX))"
    raise ValueError("不支持的值类型")


def _scope_list(raw: object) -> list[dict]:
    if not isinstance(raw, list):
        raise ValueError("scope 必须是列表")
    out = []
    for item in raw:
        if not isinstance(item, dict) or not isinstance(item.get("values"), list) or not item["values"]:
            raise ValueError("scope 必须带非空的 values")
        quote(item.get("column"))
        out.append({"column": item["column"], "values": list(item["values"])})
    return out


def _shape(page: dict) -> Table:
    if page.get("copyable") is not True:
        raise ValueError("该部分是结构或不外传的数据，不是可复制的数据行")
    found = COPYABLE.get(str(page.get("table") or "").lower())
    if found is None:
        raise ValueError("含不能复制的对象")
    db, columns, replace = str(page.get("db") or ""), page.get("columns"), page.get("replace")
    if db not in DATABASES or not isinstance(columns, list) or not columns or replace not in REPLACE_MODES:
        raise ValueError("表描述不完整")
    for name in columns:
        quote(name)
    table = Table(found[0], db, list(columns), replace=str(replace))
    table.key = [str(col) for col in (page.get("key") or [])]
    table.scope = _scope_list(page.get("scope") or [])
    table.identity = str(page.get("identity") or "")
    _canonical_names(table)
    _check_mode(table, found[1])
    return table


def _canonical_names(table: Table) -> None:
    """键、范围、标识列按列清单里的写法对齐（不区分大小写）；找不到的整个部分按需人工同步处理。"""
    actual: dict[str, str] = {}
    for name in table.columns:
        actual.setdefault(name.lower(), name)

    def fix(name: str) -> str:
        found = actual.get(name.lower())
        if found is None:
            raise ValueError("键、范围或标识列不在列清单里")
        return found

    table.key = [fix(name) for name in table.key]
    table.identity = fix(table.identity) if table.identity else ""
    for item in table.scope:
        item["column"] = fix(item["column"])


def by_design(pages: list[dict]) -> bool:
    """按设计不能复制的部分：结构类（没有表）和不在白名单里的表（如开户银行）。白名单里的表变得不能复制，不算按设计。"""
    first = pages[0] if pages and isinstance(pages[0], dict) else {}
    return first.get("copyable") is not True and str(first.get("table") or "").lower() not in COPYABLE


def _check_mode(table: Table, whole_ok: bool) -> None:
    if table.replace == "scope" and not table.scope:
        raise ValueError("缺少 scope，不能判断要替换哪些行")
    if table.replace == "key" and not table.key:
        raise ValueError("缺少 key，不能判断要替换哪些行")
    if table.replace == "table" and not whole_ok:
        raise ValueError("该表不允许整表替换")


def _merge_rows(table: Table, page: dict) -> None:
    rows = page.get("rows")
    if not isinstance(rows, list):
        raise ValueError("表描述不完整")
    for row in rows:
        if not isinstance(row, list) or len(row) != len(table.columns):
            raise ValueError("行与列清单不一致")
        table.rows.append(row)


def parse_detail(pages: list[dict]) -> tuple[list[Table], str]:
    """合并一个部分的各页，返回（要复制的表, 问题说明）；有问题说明时整个部分按「需人工同步」处理。"""
    try:
        if not pages or not all(isinstance(page, dict) for page in pages):
            return [], "明细格式不对"
        table = _shape(pages[0])
        for page in pages:
            same = _shape(page)
            if (same.name, same.db, same.columns, same.replace) != (table.name, table.db, table.columns, table.replace):
                return [], "各页的表或列清单不一致"
            _merge_rows(table, page)
    except ValueError as exc:
        return [], str(exc)
    last = pages[-1]
    if last.get("has_more") is not False or last.get("total") != len(table.rows):
        return [], "明细不完整（行数与总数不符或还有后续页）"
    return [table], ""


def _eq(column: str, value: object) -> str:
    if value is None:
        return quote(column) + " IS NULL"
    return quote(column) + " = " + literal(value)


def _scope_delete(table: Table) -> list[str]:
    conds = [quote(item["column"]) + " IN (" + ", ".join(literal(v) for v in item["values"]) + ")" for item in table.scope]
    return ["DELETE FROM " + quote(table.name) + " WHERE " + " AND ".join(conds) + ";"]


def _key_delete(table: Table) -> list[str]:
    index = [table.columns.index(col) for col in table.key]
    stmts = []
    for start in range(0, len(table.rows), DELETE_KEYS):
        parts = []
        for row in table.rows[start : start + DELETE_KEYS]:
            parts.append("(" + " AND ".join(_eq(col, row[idx]) for col, idx in zip(table.key, index)) + ")")
        stmts.append("DELETE FROM " + quote(table.name) + " WHERE " + " OR ".join(parts) + ";")
    return stmts


def _identity_delete(table: Table) -> list[str]:
    """范围或键之外的行如果占着生产在范围内用到的标识值，会让 IDENTITY_INSERT 撞主键；这些行也一并删掉（通道随后还原）。"""
    index = table.columns.index(table.identity)
    values = [row[index] for row in table.rows if row[index] is not None]
    return [
        "DELETE FROM " + quote(table.name) + " WHERE " + quote(table.identity) + " IN ("
        + ", ".join(literal(value) for value in values[start : start + IDENTITY_DELETES]) + ");"
        for start in range(0, len(values), IDENTITY_DELETES)
    ]


def delete_statements(table: Table) -> list[str]:
    if table.replace == "table":
        return ["DELETE FROM " + quote(table.name) + ";"]
    stmts = _scope_delete(table) if table.replace == "scope" else _key_delete(table)
    return stmts + (_identity_delete(table) if table.identity else [])


def insert_statements(table: Table) -> list[str]:
    """INSERT 按行数和文本长度两个上限切段，单条语句不会大到超过一个批次。"""
    head = "INSERT INTO " + quote(table.name) + " (" + ", ".join(quote(c) for c in table.columns) + ") VALUES "
    stmts: list[str] = []
    rows: list[str] = []
    size = 0
    for row in table.rows:
        text = "(" + ", ".join(literal(v) for v in row) + ")"
        if rows and (len(rows) >= INSERT_ROWS or size + len(text) > INSERT_CHARS):
            stmts.append(head + ", ".join(rows) + ";")
            rows, size = [], 0
        rows.append(text)
        size += len(text)
    if rows:
        stmts.append(head + ", ".join(rows) + ";")
    return stmts


def _wrap(table: Table, stmts: list[str]) -> str:
    on = "SET IDENTITY_INSERT " + quote(table.name) + " ON;\n" if table.identity else ""
    off = "SET IDENTITY_INSERT " + quote(table.name) + " OFF;\n" if table.identity else ""
    return "SET XACT_ABORT ON;\nBEGIN TRAN;\n" + on + "\n".join(stmts) + "\n" + off + "COMMIT;\n"


def table_batches(table: Table) -> list[str]:
    """一张表的 SQL 批次：先删（范围、键或整表），再分批插入；每批自己一个事务，按大小打包。"""
    batches: list[str] = []
    current: list[str] = []
    size = 0
    for stmt in delete_statements(table) + insert_statements(table):
        if current and size + len(stmt) > BATCH_CHARS:
            batches.append(_wrap(table, current))
            current, size = [], 0
        current.append(stmt)
        size += len(stmt)
    if current:
        batches.append(_wrap(table, current))
    return batches
