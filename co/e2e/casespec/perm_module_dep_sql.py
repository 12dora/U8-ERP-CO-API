"""模块部门数据权限验证（perm-module-dep）的 SQL：读写 AA_BusObject_base（department、iAuthType=0）、
检查操作员无部门授权与管理员标记、读写 AccInformation 部门选项、挑带部门的三类单据。

只 UPDATE 已有的 AA_BusObject_base 与 AccInformation 行，不插入不删除。所有模块与选项名均经白名单校验，
操作员与角色经 nlit 校验。perm_module_dep_samples() 进样例 SQL（samples.sample_sql）过 SQL 守卫。
"""

from __future__ import annotations

from co.e2e.casespec.flip_util import nliteral
from co.e2e.casespec.perm_check_sql import nlit
from co.e2e.perm_module_opts import ACTIVE_SPECS

DEP_OPTIONS: tuple[tuple[str, str], ...] = tuple(
    (spec.module, spec.option) for spec in ACTIVE_SPECS if spec.obj == "department" and spec.option
)
_DEP_SET = frozenset(DEP_OPTIONS)
_SWITCH_WHERE = "langid = N'zh-CN' AND iAuthType = 0 AND cBusObId = N'department'"

_PICK_TABLE: dict[str, tuple[str, str, str]] = {
    "sale_out": ("RdRecord32", "ID", ""),
    "dispatch": ("DispatchList", "DLID", "ISNULL(bReturnFlag, 0) = 0 AND "),
    "sale_invoice": ("SaleBillVouch", "SBVID", ""),
}


def _flag(value: int) -> str:
    if type(value) is not int or value not in (0, 1):
        raise ValueError("开关值必须是 0 或 1")
    return str(value)


def _who(alias: str, op: str, roles: list[str]) -> str:
    own = f"({alias}.isUserGroup = 0 AND {alias}.cUserId = {nlit(op)})"
    if not roles:
        return "(" + own + ")"
    listed = ", ".join(nlit(r) for r in roles)
    return f"({own} OR ({alias}.isUserGroup = 1 AND {alias}.cUserId IN ({listed})))"


def dept_switch_sql() -> str:
    """一行：<department 对象行数>|<bAuthControl=1 的行数>（iAuthType=0）。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CONVERT(nvarchar(12), COUNT(*)) + N'|'\n"
        "  + CONVERT(nvarchar(12), ISNULL(SUM(CASE WHEN b.bAuthControl = 1 THEN 1 ELSE 0 END), 0)) AS v\n"
        f"FROM AA_BusObject_base b WHERE b.{_SWITCH_WHERE.replace(' AND ', ' AND b.')};\n"
    )


def dept_switch_set_sql(value: int) -> str:
    """设置 department 记录级开关（0 或 1）。一行：<改动行数>。"""
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE AA_BusObject_base SET bAuthControl = {_flag(value)} WHERE {_SWITCH_WHERE};\n"
        "SELECT N'ROW:' + CONVERT(nvarchar(12), @@ROWCOUNT) AS v;\n"
    )


def dept_hold_sql(op: str, roles: list[str]) -> str:
    """一行：<部门读授权行数>|<部门数据权限管理员行数>。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + CONVERT(nvarchar(12), (SELECT COUNT(*) FROM AA_HoldAuth a\n"
        "  WHERE a.cBusObId = N'department' AND ISNULL(a.cFuncId, N'') LIKE N'%R%'\n"
        "    AND NULLIF(LTRIM(RTRIM(a.cACCode)), N'') IS NOT NULL AND " + _who("a", op, roles) + ")) + N'|'\n"
        "  + CONVERT(nvarchar(12), (SELECT COUNT(*) FROM AA_holdBusobject h\n"
        "  WHERE h.iAuthType = 0 AND h.iAdmin = 1 AND h.CBusObId = N'department' AND " + _who("h", op, roles) + ")) AS v;\n"
    )


def dep_options_read_sql() -> str:
    """每行：<cSysID>|<cName>|<is_null:0/1>|<cValue>，读全部部门数据权限选项的当前原值（保留 NULL 与空串区分）。"""
    conds = " OR ".join(f"(i.cSysID = N'{m}' AND i.cName = N'{n}')" for m, n in DEP_OPTIONS)
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + UPPER(LTRIM(RTRIM(i.cSysID))) + N'|' + LTRIM(RTRIM(i.cName)) + N'|'\n"
        "  + CASE WHEN i.cValue IS NULL THEN N'1' ELSE N'0' END + N'|'\n"
        "  + REPLACE(LTRIM(RTRIM(CONVERT(nvarchar(50), ISNULL(i.cValue, N'')))), N'|', N'/') AS v\n"
        f"FROM AccInformation i WHERE {conds};\n"
    )


def option_set_sql(module: str, name: str, value: str | None) -> str:
    """改一条白名单内的 AccInformation 部门选项（value 为 None 时恢复为 NULL）。一行：<改动行数>。"""
    pair = (module.strip().upper(), name.strip())
    if pair not in _DEP_SET:
        raise ValueError("选项不在部门权限白名单里")
    if value is None:
        lit = "NULL"
    elif value == "":
        lit = "N''"
    else:
        lit = nliteral(value, 20)
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE AccInformation SET cValue = {lit} WHERE cSysID = N'{pair[0]}' AND cName = N'{pair[1]}';\n"
        "SELECT N'ROW:' + CONVERT(nvarchar(12), @@ROWCOUNT) AS v;\n"
    )


def pick_doc_sql(kind: str) -> str:
    """挑最新一张表头 cDepCode 非空的单据 ID；没有行时无输出。"""
    spec = _PICK_TABLE.get(kind)
    if spec is None:
        raise ValueError("不支持的单据类型")
    table, id_col, extra = spec
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT TOP 1 N'ROW:' + CONVERT(nvarchar(20), {id_col}) AS v FROM {table}\n"
        f"WHERE {extra}NULLIF(LTRIM(RTRIM(cDepCode)), N'') IS NOT NULL ORDER BY {id_col} DESC;\n"
    )


def pick_dept_sql() -> str:
    """挑一个非空部门编码，供验证基础档案 archives/get department 受账套开关控制。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP 1 N'ROW:' + LTRIM(RTRIM(cDepCode)) AS v FROM Department\n"
        "WHERE NULLIF(LTRIM(RTRIM(cDepCode)), N'') IS NOT NULL ORDER BY cDepCode;\n"
    )


def perm_module_dep_samples() -> list[tuple[str, str]]:
    return [
        ("perm-mod-dep-switch", dept_switch_sql()),
        ("perm-mod-dep-switch-on", dept_switch_set_sql(1)),
        ("perm-mod-dep-switch-off", dept_switch_set_sql(0)),
        ("perm-mod-dep-hold", dept_hold_sql("op-001", ["示例角色"])),
        ("perm-mod-dep-opts", dep_options_read_sql()),
        ("perm-mod-dep-opt-set", option_set_sql("ST", "bDepartmentCheck", "True")),
        ("perm-mod-dep-opt-null", option_set_sql("ST", "bDepartmentCheck", None)),
        ("perm-mod-dep-pick-so", pick_doc_sql("sale_out")),
        ("perm-mod-dep-pick-disp", pick_doc_sql("dispatch")),
        ("perm-mod-dep-pick-inv", pick_doc_sql("sale_invoice")),
        ("perm-mod-dep-pick-dept", pick_dept_sql()),
    ]
