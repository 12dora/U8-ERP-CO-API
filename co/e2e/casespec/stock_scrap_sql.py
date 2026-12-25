"""不合格品单据用例（stock_scrap）的 SQL：挑仓库和存货、回读现存量与生成的其他出库单，临时改写选项 ST / bScrapCheck。

写语句只有 check_option_set_sql：只改选项这一行，带原值作条件，回 @@ROWCOUNT 供核对。
"""

from __future__ import annotations

from co.e2e.casespec.made_inv_sql import safe_lot
from co.e2e.casespec.stock_check_verify import pick_sql

_VALUE_MAX = 200  # AccInformation.cValue 是 nvarchar(200)
_OPTION = "cSysID = N'ST' AND cName = N'bScrapCheck'"


def stock_sql(wh: str, inv: str, batch: str = "") -> str:
    """现存量|待发数量|不合格品数量。"""
    return (
        "SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(40), ISNULL(SUM(iQuantity), 0)) + N'|'"
        " + CONVERT(varchar(40), ISNULL(SUM(fOutQuantity), 0)) + N'|' + CONVERT(varchar(40), ISNULL(SUM(fDisableQuantity), 0)) AS v"
        f" FROM dbo.CurrentStock WHERE cWhCode = N'{safe_lot(wh)}' AND cInvCode = N'{safe_lot(inv)}'"
        f" AND ISNULL(cBatch, N'') = {_batch(batch)};"
    )


def _batch(batch: str) -> str:
    return "N'" + (safe_lot(batch) if batch else "") + "'"


def made_sql(doc: int) -> str:
    """记录单生成的其他出库行：单据主键|行主键|来源|业务类型|收发类别|是否已审核|存货|批号|数量|件数|生产日期|失效日期。"""
    day = "ISNULL(CONVERT(varchar(10), s.{0}, 23), '')"
    return (
        "SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(20), r.ID) + N'|' + CONVERT(varchar(20), s.AutoID)"
        " + N'|' + ISNULL(r.cSource, N'') + N'|' + ISNULL(r.cBusType, N'') + N'|' + ISNULL(r.cRdCode, N'')"
        " + N'|' + CASE WHEN ISNULL(LTRIM(RTRIM(r.cHandler)), N'') = N'' THEN N'0' ELSE N'1' END"
        " + N'|' + LTRIM(RTRIM(s.cInvCode)) + N'|' + ISNULL(s.cBatch, N'') + N'|' + CONVERT(varchar(40), ISNULL(s.iQuantity, 0))"
        " + N'|' + CONVERT(varchar(40), ISNULL(s.iNum, 0))"
        f" + N'|' + {day.format('dMadeDate')} + N'|' + {day.format('dVDate')} AS v"
        " FROM dbo.ScrapVouch AS h JOIN dbo.RdRecord09 AS r ON r.cBusCode = h.cSpCode AND r.cSource = N'不合格品'"
        f" JOIN dbo.RdRecords09 AS s ON s.ID = r.ID WHERE h.Id = {int(doc)} AND h.cVouchType = '45' ORDER BY s.AutoID;"
    )


def lines_sql(doc: int) -> str:
    """单据行：行主键|存货|数量|单价|金额|处理方式|处理地点。"""
    return (
        "SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(20), AutoId) + N'|' + LTRIM(RTRIM(cInvCode))"
        " + N'|' + CONVERT(varchar(40), ISNULL(iQuantity, 0)) + N'|' + CONVERT(varchar(40), ISNULL(iUnitCost, 0))"
        " + N'|' + CONVERT(varchar(40), ISNULL(iPrice, 0)) + N'|' + ISNULL(cDealMode, N'') + N'|' + ISNULL(cDealPlace, N'') AS v"
        f" FROM dbo.ScrapVouchs WHERE ID = {int(doc)} ORDER BY AutoId;"
    )


def bin_pick_sql() -> str:
    """货位仓库里一种有货位存量（不少于 2）的普通存货：仓库|存货|货位。"""
    return (
        "SET NOCOUNT ON; SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(p.cWhCode)) + N'|' + LTRIM(RTRIM(p.cInvCode))"
        " + N'|' + LTRIM(RTRIM(p.cPosCode)) AS v FROM dbo.InvPositionSum AS p"
        " JOIN dbo.Warehouse AS w ON w.cWhCode = p.cWhCode AND ISNULL(w.bWhPos, 0) = 1 AND ISNULL(w.bFreeze, 0) = 0"
        " JOIN dbo.Inventory AS i ON i.cInvCode = p.cInvCode AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0"
        " AND ISNULL(i.bSerial, 0) = 0 AND ISNULL(i.iGroupType, 0) = 0 AND i.dEDate IS NULL"
        " JOIN dbo.CurrentStock AS c ON c.cWhCode = p.cWhCode AND c.cInvCode = p.cInvCode"
        " AND ISNULL(c.iQuantity, 0) - ISNULL(c.fOutQuantity, 0) >= 2"
        " WHERE ISNULL(p.iQuantity, 0) >= 2 ORDER BY p.cWhCode, p.cInvCode, p.cPosCode;"
    )


def check_option_sql() -> str:
    """一行：<选项行数>|<选项原值>；原值写成 UTF-16 的十六进制，空值是 NULL（option_value 解回）。"""
    return (
        "SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(4), COUNT(*)) + N'|'"
        " + ISNULL(MAX(CONVERT(varchar(800), CONVERT(varbinary(400), cValue), 2)), 'NULL') AS v"
        f" FROM dbo.AccInformation WHERE {_OPTION};"
    )


def option_value(raw: str) -> str | None:
    """check_option_sql 的原值：NULL 是 None，首尾空格保留。"""
    return None if raw == "NULL" else bytes.fromhex(raw).decode("utf-16-le")


def _hex(value: str) -> str:
    if len(value) > _VALUE_MAX:
        raise ValueError(f"选项值最多 {_VALUE_MAX} 个字符")
    return "0x" + value.encode("utf-16-le").hex().upper()


def check_option_set_sql(new: str | None, old: str | None) -> str:
    """把选项从 old 改成 new（只改值恰为 old 的那一行，含空值、空格）；一行：<改动行数>。"""
    value = "NULL" if new is None else f"CONVERT(nvarchar({_VALUE_MAX}), {_hex(new)})"
    same = "cValue IS NULL" if old is None else f"CONVERT(varbinary(400), cValue) = {_hex(old)}"
    return (
        f"SET NOCOUNT ON;\nUPDATE dbo.AccInformation SET cValue = {value} WHERE {_OPTION} AND {same};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def stock_scrap_samples() -> list[tuple[str, str]]:
    return [
        ("scrap_pick", pick_sql()),
        ("scrap_stock", stock_sql("W01", "I0001", "B1")),
        ("scrap_made", made_sql(1)),
        ("scrap_lines", lines_sql(1)),
        ("scrap_bin_pick", bin_pick_sql()),
        ("scrap-option", check_option_sql()),
        ("scrap-option-set", check_option_set_sql("True", "False")),
        ("scrap-option-null", check_option_set_sql(None, "True")),
    ]
