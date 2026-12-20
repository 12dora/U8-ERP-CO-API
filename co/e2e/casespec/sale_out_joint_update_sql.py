"""销售出库单复合修改（sale_out_joint_update）的回读 SQL。只读；id 只接受正整数（safe_id）再拼进 SQL。

快照一行：出库行数量|发货行数量|发货行累计出库 fOutQuantity|订单行累计发货 iFHQuantity|出库单审核人|出库日期|出库单 ufts|发货单 ufts
|发货日期。
ufts 一起比，证明失败的请求整笔回滚、连行版本都没动。
"""

from __future__ import annotations

from co.e2e.casespec.dispatch_add_sql import _one, _qty
from co.e2e.casespec.stock_misc_sql import safe_id


def snap_sql(out: str, dl_line: str) -> str:
    expr = (
        _qty("b.iQuantity") + " + N'|' + " + _qty("x.iQuantity") + " + N'|' + " + _qty("x.fOutQuantity")
        + " + N'|' + " + _qty("d.iFHQuantity") + " + N'|' + ISNULL(LTRIM(RTRIM(h.cHandler)), N'')"
        " + N'|' + CONVERT(varchar(10), h.dDate, 120)"
        " + N'|' + CONVERT(varchar(30), CONVERT(bigint, h.ufts))"
        " + N'|' + CONVERT(varchar(30), CONVERT(bigint, l.ufts))"
        " + N'|' + CONVERT(varchar(10), l.dDate, 120)"
    )
    frm = (
        "FROM dbo.rdrecord32 AS h JOIN dbo.rdrecords32 AS b ON b.ID = h.ID"
        " JOIN dbo.DispatchLists AS x ON x.iDLsID = b.iDLsID JOIN dbo.DispatchList AS l ON l.DLID = x.DLID"
        " LEFT JOIN dbo.SO_SODetails AS d ON d.iSOsID = x.iSOsID"
        f" WHERE h.ID = {safe_id(out)} AND b.iDLsID = {safe_id(dl_line)}"
    )
    return _one(expr, frm)


def out_line_sql(out: str) -> str:
    """出库单的第一行 AutoID（用例自己生成的出库单只有一行）。"""
    return _one("CONVERT(varchar(20), MIN(b.AutoID))", f"FROM dbo.rdrecords32 AS b WHERE b.ID = {safe_id(out)}")


def closed_month_sql(flag: str = "bflag_ST", limit: int = 1, order: str = "DESC") -> str:
    """库存（bflag_ST）或销售管理（bflag_SA）已结账的最多 limit 个月：年|月；没有时没有行。"""
    if flag not in ("bflag_ST", "bflag_SA"):
        raise ValueError(flag)
    if type(limit) is not int or not (1 <= limit <= 12):
        raise ValueError("limit 必须是 1 到 12 的整数")
    if order not in ("DESC", "ASC"):
        raise ValueError("order 只能是 DESC 或 ASC")
    frm = (
        f"FROM dbo.GL_mend AS m WHERE ISNULL(m.{flag}, 0) <> 0 AND m.iperiod BETWEEN 1 AND 12"
        f" ORDER BY m.iyear {order}, m.iperiod {order}"
    )
    return _one("CONVERT(varchar(4), m.iyear) + N'|' + CONVERT(varchar(2), m.iperiod)", frm).replace(
        "SELECT N'ROW:'", f"SELECT TOP ({limit}) N'ROW:'"
    )


def sale_out_joint_samples() -> list[tuple[str, str]]:
    return [
        ("sojoint-snap", snap_sql("101", "100")),
        ("sojoint-line", out_line_sql("101")),
        ("sojoint-closed", closed_month_sql()),
        ("sojoint-closed-sa", closed_month_sql("bflag_SA")),
    ]
