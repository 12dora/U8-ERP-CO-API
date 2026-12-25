"""到货单、采购退货单、到货拒收单的件数、自由项与多来源用例（pu_aux）的回读 SQL。只读，都返回 ROW:a|b|…；id 只接受正整数。"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id

ROW_COLS = 6
ARR_SUM_COLS = 4
PO_SUM_COLS = 6


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _num(col: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,6), ISNULL({col}, 0)))"


def _join(cols: tuple[str, ...]) -> str:
    return " + N'|' + ".join(_num(col) for col in cols)


def row_sql(doc: int, source: str, line: int) -> str:
    """单据里指向该来源行（source：iCorId 到货行，iPOsID 订单行）的行：Autoid|数量|件数|换算率|单位（空写 -）|自由项 1（空写 -）。"""
    if source not in ("iCorId", "iPOsID"):
        raise ValueError("来源列不对")
    return _row(f"s.ID = {safe_id(str(doc))} AND s.{source} = {safe_id(str(line))}")


def first_row_sql(doc: int) -> str:
    """单据的第一行，列同 row_sql。"""
    key = safe_id(str(doc))
    return _row(f"s.Autoid = (SELECT MIN(t.Autoid) FROM dbo.PU_ArrivalVouchs AS t WHERE t.ID = {key})")


def _row(where: str) -> str:
    expr = (
        "CONVERT(varchar(20), s.Autoid) + N'|' + " + _join(("s.iQuantity", "s.iNum", "s.iinvexchrate"))
        + " + N'|' + ISNULL(NULLIF(s.cUnitID, N''), N'-') + N'|' + ISNULL(NULLIF(s.cFree1, N''), N'-')"
    )
    return _one(expr, f"FROM dbo.PU_ArrivalVouchs AS s WHERE {where}")


def arr_sums_sql(line: int) -> str:
    """原到货单行：累计退货数量|累计退货件数|累计拒收数量|累计拒收件数。"""
    cols = ("s.fRetQuantity", "s.fRetNum", "s.fRefuseQuantity", "s.fRefuseNum")
    return _one(_join(cols), f"FROM dbo.PU_ArrivalVouchs AS s WHERE s.Autoid = {safe_id(str(line))}")


def po_sums_sql(line: int) -> str:
    """采购订单行：累计到货数量|件数|到货数量|到货件数|累计退货数量|件数。"""
    cols = ("d.iArrQTY", "d.iArrNum", "d.fPoArrQuantity", "d.fPoArrNum", "d.fPoRetQuantity", "d.fPoRetNum")
    return _one(_join(cols), f"FROM dbo.PO_Podetails AS d WHERE d.ID = {safe_id(str(line))}")


def free_value_sql() -> str:
    """自由项 1（自定义项号 20）的一个档案值，没有返回空。"""
    return _one("MIN(u.cValue)", "FROM dbo.UserDefine AS u WHERE u.cID = N'20'")


def num_digits_sql() -> str:
    """账套的件数小数位。"""
    return _one("CONVERT(varchar(10), a.cValue)", "FROM dbo.AccInformation AS a WHERE a.cSysID = N'AA' AND a.cName = N'iNumDecDgt'")


def qty_digits_sql() -> str:
    """账套的数量小数位。"""
    return _one("CONVERT(varchar(10), a.cValue)", "FROM dbo.AccInformation AS a WHERE a.cSysID = N'AA' AND a.cName = N'iStrsQuanDecDgt'")


def pu_aux_samples() -> list[tuple[str, str]]:
    return [
        ("pu-aux-row", row_sql(100, "iCorId", 101)),
        ("pu-aux-first-row", first_row_sql(100)),
        ("pu-aux-arr-sums", arr_sums_sql(101)),
        ("pu-aux-po-sums", po_sums_sql(101)),
        ("pu-aux-free-value", free_value_sql()),
        ("pu-aux-num-digits", num_digits_sql()),
        ("pu-aux-qty-digits", qty_digits_sql()),
    ]
