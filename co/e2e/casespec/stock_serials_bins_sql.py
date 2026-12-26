"""同时带序列号和货位的单据用例（stock_serials_bins）的只读回读 SQL。编码只接受 safe_lot 的字符集，id 只接受正整数。"""

from __future__ import annotations

from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.stock_plus_sql import safe_lot
from co.e2e.casespec.stock_serials_gen_sql import DETAILS


def _qty(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(20, 2), ISNULL({expr}, 0)))"


def stock_sql(wh: str, inv: str) -> str:
    """货位结存（货位=数量/件数，不列全 0 的）| 现存量 | 待入 | 待出。"""
    where = f"cWhCode = N'{safe_lot(wh)}' AND cInvCode = N'{safe_lot(inv)}'"
    bins = (f"SELECT N',' + LTRIM(RTRIM(cPosCode)) + N'=' + {_qty('SUM(iQuantity)')} + N'/' + {_qty('SUM(iNum)')} FROM dbo.InvPositionSum"
            f" WHERE {where} GROUP BY cPosCode HAVING SUM(ISNULL(iQuantity, 0)) <> 0 OR SUM(ISNULL(iNum, 0)) <> 0 ORDER BY cPosCode FOR XML PATH(N'')")
    sums = " + N'|' + ".join(_qty(f"SUM({name})") for name in ("iQuantity", "fInQuantity", "fOutQuantity"))
    return (f"SET NOCOUNT ON;\nSELECT N'ROW:' + ISNULL(STUFF(({bins}), 1, 1, N''), N'') + N'|' + {sums} AS v"
            f" FROM dbo.CurrentStock WHERE {where};\n")


def set_bin_sql(wh: str, inv: str, pos: str, qty: int) -> str:
    """改自建存货一个货位的结存数量（造「货位存量不足」）；返回改动行数。"""
    return (f"SET NOCOUNT ON;\nUPDATE dbo.InvPositionSum SET iQuantity = {int(qty)} WHERE cWhCode = N'{safe_lot(wh)}'"
            f" AND cInvCode = N'{safe_lot(inv)}' AND cPosCode = N'{safe_lot(pos)}';\n"
            "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n")


def doc_sql(short: str, doc: int) -> str:
    """单据的表头行数 | 表体行数 | 已录序列号个数合计 | 货位记录数 | 序列号明细数；删除后都是 0。"""
    if short not in DETAILS or short == "12":
        raise ValueError(f"不支持的单据短码：{short}")
    ref = safe_id(str(doc))
    parts = (
        f"SELECT COUNT(*) FROM dbo.rdrecord{short} WHERE ID = {ref}",
        f"SELECT COUNT(*) FROM dbo.rdrecords{short} WHERE ID = {ref}",
        f"SELECT ISNULL(SUM(iInvSNCount), 0) FROM dbo.rdrecords{short} WHERE ID = {ref}",
        f"SELECT COUNT(*) FROM dbo.InvPosition WHERE RdID = {ref} AND cvouchtype = N'{short}'",
        f"SELECT COUNT(*) FROM dbo.{DETAILS[short]} WHERE iVouchID = {ref}",
    )
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + " + N'|' + ".join(f"CONVERT(varchar(12), ({part}))" for part in parts) + " AS v;\n"


def ordered_sql(line: str) -> str:
    """采购订单行的累计入库数量两列：iReceivedQTY | freceivedqty。"""
    return (f"SET NOCOUNT ON;\nSELECT N'ROW:' + {_qty('iReceivedQTY')} + N'|' + {_qty('freceivedqty')} AS v"
            f" FROM dbo.PO_Podetails WHERE ID = {safe_id(line)};\n")


def dispatched_sql(line: str) -> str:
    """发货单行的累计出库数量 | 件数。"""
    return (f"SET NOCOUNT ON;\nSELECT N'ROW:' + {_qty('fOutQuantity')} + N'|' + {_qty('fOutNum')} AS v"
            f" FROM dbo.DispatchLists WHERE iDLsID = {safe_id(line)};\n")


def serials_bins_samples() -> list[tuple[str, str]]:
    return [
        ("stock_serials_bins_stock", stock_sql("W01", "9195001")),
        ("stock_serials_bins_set_bin", set_bin_sql("W01", "9195001", "P01", 0)),
        ("stock_serials_bins_doc", doc_sql("32", 1)),
        ("stock_serials_bins_ordered", ordered_sql("1")),
        ("stock_serials_bins_dispatched", dispatched_sql("1")),
    ]
