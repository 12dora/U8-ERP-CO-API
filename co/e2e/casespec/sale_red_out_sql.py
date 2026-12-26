"""红字销售出库用例（sale_red_out）的挑单与回读 SQL。

RO_PACKS 进挑单，has_ro / ro_sql 进 stash / pred 的回读，ro_samples() 进样例 SQL。
标识符都是常量，id 只接受正整数再拼进 SQL。数量统一 decimal(18,4) 文本（例如 -1.0000）。
"""

from __future__ import annotations

from co.e2e.casespec.flow_pick_sql import plain_agreement_or_none
from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.sale_out_trim_sql import _bit


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _qty(col: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL({col}, 0)))"


def ro_src_sql() -> str:
    # 已审核、未关闭、非期初的蓝字发货行，挂未关闭的订单行，未开票可退与未退数量都 >= 1，已出过库；
    # 行上有仓库（货位仓也行，U8 自己带出货位），存货不管保质期，批次存货行上有批号（整张红字出库不必另给批号、货位）。
    # 发货单 DLID|发货行 iDLsID。
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), h.DLID) + N'|' + CONVERT(varchar(20), x.iDLsID) AS v
FROM dbo.DispatchList AS h
JOIN dbo.DispatchLists AS x ON x.DLID = h.DLID
JOIN dbo.SO_SODetails AS so ON so.iSOsID = x.iSOsID
JOIN dbo.Inventory AS i ON i.cInvCode = x.cInvCode
CROSS APPLY (SELECT ISNULL(x.iQuantity, 0) AS q, ISNULL(x.iSettleQuantity, 0) AS s, ISNULL(x.fretqtywkp, 0) AS k,
  ISNULL(x.iRetQuantity, 0) AS r) AS n
WHERE h.cVouchType = N'05'
  AND ISNULL(h.bReturnFlag, 0) = 0
  AND ISNULL(h.bFirst, 0) = 0
  AND LTRIM(RTRIM(ISNULL(h.cVerifier, N''))) <> N''
  AND LTRIM(RTRIM(ISNULL(h.cCloser, N''))) = N''
  AND LTRIM(RTRIM(ISNULL(x.cSCloser, N''))) = N''
  AND LTRIM(RTRIM(ISNULL(so.cSCloser, N''))) = N''
  AND ISNULL(so.iFHQuantity, 0) >= 1
  AND ISNULL(x.fOutQuantity, 0) >= 1
  AND ISNULL(i.bInvQuality, 0) = 0
  AND (ISNULL(i.bInvBatch, 0) = 0 OR LTRIM(RTRIM(ISNULL(x.cBatch, N''))) <> N'')
  AND n.q - n.r >= 1
  AND n.q - n.s - n.k >= 1
  AND {plain_agreement_or_none("h")}
ORDER BY h.DLID DESC, x.iDLsID;
"""


RO_PACKS = (("ro_src", ("ro_src", "ro_line"), (True, True), ro_src_sql),)


# ---- 回读 ----


def _ret_out(doc: str, _bag: dict[str, str]) -> str:
    # 退货单各行累计出库数量之和，带符号（红字出库保存后减 1，删除后回到原值）。
    return _one(_qty("SUM(ISNULL(x.fOutQuantity, 0))"), f"FROM dbo.DispatchLists AS x WHERE x.DLID = {safe_id(doc)}")


def _out_shape(doc: str, bag: dict[str, str]) -> str:
    # 新出库单：来源是发货单(1/0)|cDLCode 是本用例的退货单 DLID(1/0)|表体数量合计。应是 1|1|-1.0000。
    raw = bag.get("ro_ret", "")
    ret = safe_id(raw) if raw else "0"  # 还没记下退货单时比不上（样例 SQL、接线测试）
    expr = (
        "CASE WHEN MAX(h.cSource) = N'发货单' THEN N'1' ELSE N'0' END + N'|' + "
        f"CASE WHEN MAX(h.cDLCode) = N'{ret}' THEN N'1' ELSE N'0' END + N'|' + " + _qty("SUM(b.iQuantity)")
    )
    frm = f"FROM dbo.rdrecord32 AS h JOIN dbo.rdrecords32 AS b ON b.ID = h.ID WHERE h.ID = {safe_id(doc)}"
    return _one(expr, frm)


def _out_gone(doc: str, _bag: dict[str, str]) -> str:
    ref = safe_id(doc)
    expr = (
        f"CONVERT(varchar(20), (SELECT COUNT(*) FROM dbo.rdrecord32 AS h WHERE h.ID = {ref})"
        f" + (SELECT COUNT(*) FROM dbo.rdrecords32 AS b WHERE b.ID = {ref}))"
    )
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v;\n"


_READBACK = {"ro_outq": _ret_out, "ro_shape": _out_shape, "ro_gone": _out_gone}


def has_ro(name: str) -> bool:
    return name in _READBACK


def ro_sql(name: str, doc_id: str, bag: dict[str, str]) -> str:
    builder = _READBACK.get(name)
    if builder is None:
        raise ValueError("未知 SQL")
    return builder(doc_id, bag)


def ro_settled_sql(dl: str, line: str) -> str:
    """退货行「结算完毕」标记的原值：1|<bSettleAll>，NULL 时后一段为空。"""
    expr = "N'1|' + ISNULL(CONVERT(varchar(1), x.bSettleAll), N'')"
    return _one(expr, f"FROM dbo.DispatchLists AS x WHERE x.DLID = {safe_id(dl)} AND x.iDLsID = {safe_id(line)}")


def ro_settle_sql(dl: str, line: str, value: str) -> str:
    """写自建退货行的「结算完毕」标记（1、0，空串为 NULL）；一行：<改动行数>。"""
    return f"""SET NOCOUNT ON;
UPDATE dbo.DispatchLists SET bSettleAll = {_bit(value)} WHERE DLID = {safe_id(dl)} AND iDLsID = {safe_id(line)};
SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;
"""


def ro_samples() -> list[tuple[str, str]]:
    rows = [("more-" + lead.replace("_", "-"), sql()) for lead, _names, _flags, sql in RO_PACKS]
    rows.append(("more-ro-settled", ro_settled_sql("100", "101")))
    rows.append(("more-ro-settle", ro_settle_sql("100", "101", "1")))
    rows.extend(("more-" + name.replace("_", "-"), fn("100", {"ro_ret": "90"})) for name, fn in _READBACK.items())
    return rows
