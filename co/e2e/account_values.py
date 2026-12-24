"""账套取值：本位币、可用的外币、缺省税率。

一次运行读一次（read_sql，casespec/picks.fill_bag 写进 Env.bag），用例正文和挑单从 bag 取。
只要本位币的 SQL 嵌 HOME_SQL 子查询。币种名称和税率不写进用例。
"""

from __future__ import annotations

from collections.abc import Mapping
from decimal import ROUND_HALF_UP, Decimal, InvalidOperation

HOME_SQL = "(SELECT TOP (1) f.cexch_name FROM dbo.foreigncurrency AS f WHERE f.iotherused = -1)"
# 非本位币、不按除法折算（bcal = 0，接口不支持）的币种里取一个：有记账汇率的优先，其次有同币种末级科目的，最后按档案顺序。
FOREIGN_SQL = (
    "(SELECT TOP (1) f.cexch_name FROM dbo.foreigncurrency AS f WHERE ISNULL(f.iotherused, 0) <> -1"
    " AND ISNULL(f.bcal, 1) <> 0"
    " ORDER BY CASE WHEN EXISTS (SELECT 1 FROM dbo.exch AS r WHERE r.cexch_name = f.cexch_name) THEN 0 ELSE 1 END,"
    " CASE WHEN EXISTS (SELECT 1 FROM dbo.code AS k WHERE k.bend = 1 AND k.cexch_name = f.cexch_name)"
    " THEN 0 ELSE 1 END, f.i_id)"
)
# 销项税率默认值（系统选项 AA.iTaxRateDefault）。
_TAX_SQL = (
    "(SELECT TOP (1) a.cValue FROM dbo.AccInformation AS a WHERE a.cSysID = N'AA' AND a.cName = N'iTaxRateDefault'"
    " AND ISNUMERIC(a.cValue) = 1)"
)
KEYS = ("home_currency", "fx_currency", "tax_rate")
# 账套里读不到时的取值。
DEFAULT_HOME = "人民币"
DEFAULT_TAX_RATE = Decimal("13")
NO_FOREIGN = "账套没有可用的外币"


def read_sql() -> str:
    """一行：<本位币>|<外币，没有为空>|<缺省税率，取不到为空>。"""
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT N'ROW:' + ISNULL({HOME_SQL}, N'') + N'|' + ISNULL({FOREIGN_SQL}, N'') + N'|'\n"
        f"  + ISNULL(CONVERT(varchar(40), CONVERT(decimal(9, 4), {_TAX_SQL})), N'') AS v;\n"
    )


def parse(cell: str) -> dict[str, str]:
    """read_sql 的结果 → bag 键值；取不到的键不写。"""
    parts = [part.strip() for part in (cell or "").split("|")]
    if len(parts) != len(KEYS):
        return {}
    return {key: part for key, part in zip(KEYS, parts) if part}


def literal(name: str) -> str:
    """币种名称拼进 SQL；空名称为 NULL（任何比较都不成立）。"""
    return "N'" + name.replace("'", "''") + "'" if name else "NULL"


def home_currency(bag: Mapping[str, str]) -> str:
    return bag.get("home_currency") or DEFAULT_HOME


def fx_currency(bag: Mapping[str, str]) -> str:
    """可用的外币；账套没有时为空串。"""
    return bag.get("fx_currency") or ""


def _rate(bag: Mapping[str, str]) -> Decimal:
    try:
        return Decimal(bag.get("tax_rate") or DEFAULT_TAX_RATE)
    except InvalidOperation:
        return DEFAULT_TAX_RATE


def _number(value: Decimal) -> int | float:
    return int(value) if value == value.to_integral_value() else float(value)


def tax_rate(bag: Mapping[str, str]) -> int | float:
    return _number(_rate(bag))


def other_tax_rate(bag: Mapping[str, str]) -> int:
    """和缺省税率不同的一个税率（改税率的用例用）。"""
    return 9 if _rate(bag) != 9 else 6


def rate_text(bag: Mapping[str, str]) -> str:
    """回读 SQL 按 decimal(x, 0) 输出税率时的写法。"""
    return str(_rate(bag).quantize(Decimal(1), rounding=ROUND_HALF_UP))


def taxed(bag: Mapping[str, str], net: int | str) -> Decimal:
    """无税价按缺省税率折成含税价，2 位小数。"""
    return (Decimal(net) * (1 + _rate(bag) / 100)).quantize(Decimal("0.01"), rounding=ROUND_HALF_UP)


def home_fields(bag: Mapping[str, str]) -> dict:
    """本位币单据表头的币种、汇率、税率。"""
    return {"cexch_name": home_currency(bag), "iExchRate": 1, "iTaxRate": tax_rate(bag)}
