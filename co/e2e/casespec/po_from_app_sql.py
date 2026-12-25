"""采购订单参照请购单用例的回读语句。"""

from __future__ import annotations

from collections.abc import Sequence


def _ids(values: Sequence[int]) -> str:
    return ", ".join(str(int(one)) for one in values)


def received_sql(line_ids: Sequence[int]) -> str:
    """各请购单行的累计订货数量，按 AutoID 排序，竖线分隔。"""
    return (
        "SELECT N'ROW:' + STUFF((SELECT N'|' + CONVERT(nvarchar(40), CONVERT(decimal(18, 4), ISNULL(s.iReceivedQTY, 0))) "
        f"FROM dbo.PU_AppVouchs AS s WHERE s.AutoID IN ({_ids(line_ids)}) ORDER BY s.AutoID FOR XML PATH('')), 1, 1, N'')"
    )


def order_lines_sql(po_id: int) -> str:
    """订单行：行主键，按所参照的请购单行 AutoID 排序；来源字段不对的行记 0。"""
    return (
        "SELECT N'ROW:' + STUFF((SELECT N'|' + CONVERT(nvarchar(20), CASE WHEN d.cSource = N'app' AND a.cCode = d.cUpSOCode "
        "THEN d.ID ELSE 0 END) FROM dbo.PO_Podetails AS d "
        "INNER JOIN dbo.PU_AppVouchs AS s ON s.AutoID = d.iAppIds INNER JOIN dbo.PU_AppVouch AS a ON a.ID = s.ID "
        f"WHERE d.POID = {int(po_id)} ORDER BY s.AutoID FOR XML PATH('')), 1, 1, N'')"
    )


def po_from_app_samples() -> list[tuple[str, str]]:
    return [("pfa-received", received_sql([100, 101])), ("pfa-order-lines", order_lines_sql(100))]
