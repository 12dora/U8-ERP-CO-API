"""保质期存货出库用例（shelf_out）的回读 SQL，以及给自建到货单写批次日期的一条。编码只接受 safe_lot 允许的字符，id 只接受正整数。"""

from __future__ import annotations

from datetime import date

from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.stock_plus_sql import safe_lot

# 结存表和单据表体各日期列：生产、失效、保质期、单位、有效期至、有效期显示、推算方式。
_DOC = ("dMadeDate", "dVDate", "iMassDate", "cMassUnit", "dExpirationdate", "cExpirationdate", "iExpiratDateCalcu")
_STOCK = ("dMdate", "dVDate", "iMassDate", "cMassUnit", "dExpirationdate", "cExpirationdate", "iExpiratDateCalcu")
_DATES = {"dMadeDate", "dMDate", "dMdate", "dVDate", "dDisDate", "dExpirationdate"}
_TABLES = {
    "material_out": "rdrecords11", "other_out": "rdrecords09", "purchase_in": "rdrecords01", "sale_out": "rdrecords32",
    "position_adjust": "AdjustPVouchs", "dispatch": "DispatchLists", "transfer": "TransVouchs",
    "stock_opening": "rdrecords34",
}


def _text(column: str) -> str:
    if column == "cMassUnit":
        # 没有保质期的记录上 U8 写 0 或空，视为同一值。
        return f"ISNULL(CONVERT(varchar(40), NULLIF({column}, 0)), N'')"
    style = ", 23" if column in _DATES else ""
    return f"ISNULL(CONVERT(varchar(40), {column}{style}), N'')"


def _join(columns: tuple[str, ...]) -> str:
    return " + N'|' + ".join(_text(column) for column in columns)


def _rows(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def stock_rows_sql(inv: str) -> str:
    """现存量：仓库|批号|七个日期列|数量|待入|待出。"""
    expr = _join(("cWhCode", "cBatch", *_STOCK, "iQuantity", "fInQuantity", "fOutQuantity"))
    return _rows(expr, f"FROM dbo.CurrentStock WHERE cInvCode = N'{safe_lot(inv)}' ORDER BY cWhCode, cBatch, dMdate")


def pos_rows_sql(inv: str) -> str:
    """货位结存：货位|批号|七个日期列|数量。"""
    expr = _join(("cPosCode", "cBatch", *_DOC, "iQuantity"))
    return _rows(expr, f"FROM dbo.InvPositionSum WHERE cInvCode = N'{safe_lot(inv)}' ORDER BY cPosCode, cBatch, dMadeDate")


def line_rows_sql(kind: str, doc: int, inv: str) -> str:
    """单据表体里该存货各行：批号|七个日期列。发货单的生产日期列叫 dMDate、主键列叫 DLID。"""
    columns, key, row_key = _DOC, "ID", "AutoID"
    if kind == "position_adjust":
        columns = ("dMadeDate", "dDisDate", *_DOC[2:])
    if kind == "transfer":
        columns = ("dMadeDate", "dDisDate", *_DOC[2:])
    if kind == "dispatch":
        columns, key, row_key = ("dMDate", *_DOC[1:]), "DLID", "iDLsID"
    expr = _join(("cTVBatch" if kind == "transfer" else "cBatch", *columns))
    where = f"WHERE {key} = {safe_id(str(doc))} AND cInvCode = N'{safe_lot(inv)}' ORDER BY {row_key}"
    return _rows(expr, f"FROM dbo.{_TABLES[kind]} {where}")


def line_id_sql(kind: str, doc: int) -> str:
    """单据第一行的 AutoID。"""
    frm = f"FROM dbo.{_TABLES[kind]} WHERE ID = {safe_id(str(doc))}"
    return _rows("ISNULL(CONVERT(varchar(20), MIN(AutoID)), N'')", frm)


def codes_sql() -> str:
    """入库收发类别|出库收发类别|客户。"""
    rd = "(SELECT TOP (1) LTRIM(RTRIM(cRdCode)) FROM dbo.Rd_Style WHERE bRdFlag = {} AND bRdEnd = 1 ORDER BY cRdCode)"
    cus = "(SELECT TOP (1) LTRIM(RTRIM(cCusCode)) FROM dbo.Customer WHERE dEndDate IS NULL ORDER BY cCusCode)"
    return _rows(f"{rd.format(1)} + N'|' + {rd.format(0)} + N'|' + {cus}", "")


def other_wh_sql(wh: str) -> str:
    """调拨的转入仓：另一个不管货位、未停用的仓库。"""
    frm = f"FROM dbo.Warehouse WHERE ISNULL(bWhPos, 0) = 0 AND dWhEndDate IS NULL AND cWhCode <> N'{safe_lot(wh)}'"
    return _rows("ISNULL(MIN(LTRIM(RTRIM(cWhCode))), N'')", frm)


def shelf_out_samples() -> list[tuple[str, str]]:
    return [
        ("shelf-stock-rows", stock_rows_sql("0001")),
        ("shelf-pos-rows", pos_rows_sql("0001")),
        ("shelf-line-rows", line_rows_sql("material_out", 1, "0001")),
        ("shelf-adjust-rows", line_rows_sql("position_adjust", 1, "0001")),
        ("shelf-line-id", line_id_sql("other_out", 1)),
        ("shelf-codes", codes_sql()),
        ("shelf-other-wh", other_wh_sql("01")),
        ("shelf-arrival-dates", arrival_dates_sql(1, "2026-01-01", "2026-01-31", 30)),
    ]


def arrival_dates_sql(line: int, made: str, valid: str, days: int) -> str:
    """给自建到货单的一行写生产日期、失效日期和保质期（日），同 U8 客户端录入；接口生成到货单不收这几列。返回改动行数。
    不写批号：保存之后再补批号，删单后这个批号的现存量会留下负的待入数量。"""
    return (f"SET NOCOUNT ON;\nUPDATE dbo.PU_ArrivalVouchs SET dPDate = '{date.fromisoformat(made)}',"
            f" dVDate = '{date.fromisoformat(valid)}', imassdate = {int(days)}, cmassunit = 3 WHERE Autoid = {safe_id(str(line))};\n"
            "SELECT N'ROW:' + CONVERT(varchar(10), @@ROWCOUNT) AS v;\n")
