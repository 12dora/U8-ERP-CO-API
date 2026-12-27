"""写路由权限用例的 SQL：记录级数据权限开关与模块选项的查改、测试操作员本人的数据权限行、挑另一个末级货位。

只动测试账套的 AA_BusObject_base（iAuthType = 0 的已有对象行）、AccInformation（清单里的已有选项行）和「测试操作员本人」
（isUserGroup = 0）的 AA_HoldAuth 行；插入前调用方先确认本人在这些对象上没有任何行，删除删到的只会是本用例插入的行。
拼进 SQL 的只有经 nlit 校验的操作员编码、经 safe_lot 校验的档案编码和本模块固定清单里的对象号、选项名。
"""

from __future__ import annotations

from co.e2e.casespec.perm_check_sql import nlit
from co.e2e.casespec.stock_plus_sql import safe_lot

# 对象号 →（模块，控制它的选项）。
OPTIONS = {"warehouse": ("ST", "bWarehouseCheck"), "position": ("ST", "bPostionCheck"), "customer": ("SA", "bAuth_Cus"),
           "inventory": ("SA", "bAuth_Inv")}
STOCK_OBJECTS = ("warehouse", "position")
SALE_OBJECTS = ("customer",)


def _obj(name: str) -> str:
    if name not in OPTIONS:
        raise ValueError("对象号不在清单里")
    return "N'" + name + "'"


def _flag(value: int) -> str:
    if type(value) is not int or value not in (0, 1):
        raise ValueError("开关原值不能拼进 SQL")
    return str(value)


def _bus(name: str) -> str:
    return f"langid = N'zh-CN' AND iAuthType = 0 AND cBusObId = {_obj(name)}"


def _opt(name: str) -> str:
    _obj(name)
    module, option = OPTIONS[name]
    return f"cSysID = N'{module}' AND cName = N'{option}'"


def state_sql(op: str, names: tuple[str, ...] = STOCK_OBJECTS) -> str:
    """一行：各对象开关|各对象的模块选项|本人数据权限行数|本人数据权限管理员行数。缺行记 -。"""
    buses = " + N'|' + ".join(
        f"ISNULL((SELECT TOP (1) CONVERT(varchar(1), ISNULL(bAuthControl, 0)) FROM AA_BusObject_base WHERE {_bus(n)}), '-')"
        for n in names
    )
    opts = " + N'|' + ".join(
        f"ISNULL((SELECT TOP (1) cValue FROM AccInformation WHERE {_opt(n)}), N'-')" for n in names
    )
    inlist = ", ".join(_obj(n) for n in names)
    hold = f"SELECT COUNT(*) FROM AA_HoldAuth WHERE isUserGroup = 0 AND cUserId = {nlit(op)} AND cBusObId IN ({inlist})"
    admin = (f"SELECT COUNT(*) FROM AA_holdBusobject WHERE isUserGroup = 0 AND cUserId = {nlit(op)}"
             f" AND iAdmin = 1 AND CBusObId IN ({inlist})")
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT N'ROW:' + {buses} + N'|' + {opts} + N'|'\n"
        f"  + CONVERT(varchar(12), ({hold})) + N'|' + CONVERT(varchar(12), ({admin})) AS v;\n"
    )


def bus_set_sql(name: str, value: int) -> str:
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE AA_BusObject_base SET bAuthControl = {_flag(value)} WHERE {_bus(name)};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def option_set_sql(name: str, value: str) -> str:
    """选项值只收 True / False（账套里的原写法）。"""
    if value not in ("True", "False"):
        raise ValueError("选项值不能拼进 SQL")
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE AccInformation SET cValue = N'{value}' WHERE {_opt(name)};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def grant_sql(op: str, name: str, code: str) -> str:
    return (
        "SET NOCOUNT ON;\n"
        "INSERT INTO AA_HoldAuth (cUserId, cBusObId, cACCode, isUserGroup, cFuncId)\n"
        f"VALUES ({nlit(op)}, {_obj(name)}, N'{safe_lot(code)}', 0, N'RW');\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def revoke_sql(op: str, name: str) -> str:
    """删掉本人在该对象上的全部行（用例开始前已确认本人没有行）。一行：删后剩下的行数。"""
    where = f"isUserGroup = 0 AND cUserId = {nlit(op)} AND cBusObId = {_obj(name)}"
    return (
        "SET NOCOUNT ON;\n"
        f"DELETE FROM AA_HoldAuth WHERE {where};\n"
        f"SELECT N'ROW:' + CONVERT(varchar(12), (SELECT COUNT(*) FROM AA_HoldAuth WHERE {where})) AS v;\n"
    )


def other_pos_sql(wh: str, pos: str) -> str:
    """同一仓库里另一个末级货位；没有时没有行。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(p.cPosCode)) AS v FROM dbo.Position AS p\n"
        f"WHERE p.cWhCode = N'{safe_lot(wh)}' AND p.cPosCode <> N'{safe_lot(pos)}' AND ISNULL(p.bPosEnd, 0) = 1\n"
        "ORDER BY p.cPosCode;\n"
    )


def perm_write_samples() -> list[tuple[str, str]]:
    return [
        ("perm-write-state", state_sql("op-001")),
        ("perm-write-bus", bus_set_sql("warehouse", 1)),
        ("perm-write-option", option_set_sql("position", "True")),
        ("perm-write-grant", grant_sql("op-001", "warehouse", "W01")),
        ("perm-write-revoke", revoke_sql("op-001", "position")),
        ("perm-write-sale-state", state_sql("op-001", SALE_OBJECTS)),
        ("perm-write-sale-option", option_set_sql("customer", "True")),
        ("perm-write-other-pos", other_pos_sql("W01", "A01")),
    ]
