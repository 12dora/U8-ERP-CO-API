"""业务链路用例（组合写入、整条链）的 SQL 回读（表头/表体存在性、最大主键、发货单备注）。均经 sqlguard。"""

from __future__ import annotations

import re

_NONNEG = re.compile(r"^[0-9]{1,10}\Z")
_POS = re.compile(r"^[1-9][0-9]{0,9}\Z")

# 单据类型 → (表头表, 表头主键列, 表体表, 表体关联列)
_TABLES: dict[str, tuple[str, str, str, str]] = {
    "sale_order": ("dbo.SO_SOMain", "ID", "dbo.SO_SODetails", "ID"),
    "dispatch": ("dbo.DispatchList", "DLID", "dbo.DispatchLists", "DLID"),
    "sale_invoice": ("dbo.SaleBillVouch", "SBVID", "dbo.SaleBillVouchs", "SBVID"),
    "other_out": ("dbo.RdRecord09", "ID", "dbo.rdrecords09", "ID"),
    "sale_out": ("dbo.RdRecord32", "ID", "dbo.rdrecords32", "ID"),
    "sale_return": ("dbo.DispatchList", "DLID", "dbo.DispatchLists", "DLID"),
    "purchase_order": ("dbo.PO_Pomain", "POID", "dbo.PO_Podetails", "POID"),
    "arrival": ("dbo.PU_ArrivalVouch", "ID", "dbo.PU_ArrivalVouchs", "ID"),
    "purchase_return": ("dbo.PU_ArrivalVouch", "ID", "dbo.PU_ArrivalVouchs", "ID"),
    "purchase_in": ("dbo.RdRecord01", "ID", "dbo.rdrecords01", "ID"),
    "purchase_invoice": ("dbo.PurBillVouch", "PBVID", "dbo.PurBillVouchs", "PBVID"),
    "purchase_settle": ("dbo.PurSettleVouch", "PSVID", "dbo.PurSettleVouchs", "PSVID"),
    "ar_receipt": ("dbo.Ap_CloseBill", "iID", "dbo.Ap_CloseBills", "iID"),
    "ap_payment": ("dbo.Ap_CloseBill", "iID", "dbo.Ap_CloseBills", "iID"),
    # 应收单表体按 cLink 挂表头，主键查不到，存在性只看表头。
    "ar_bill": ("dbo.Ap_Vouch", "Auto_ID", "dbo.Ap_Vouch", "Auto_ID"),
}


def _spec(kind: str) -> tuple[str, str, str, str]:
    found = _TABLES.get(kind)
    if found is None:
        raise ValueError("不支持的单据类型：" + kind)
    return found


def head_table(kind: str) -> str:
    """返回单据类型对应的表头表名（schema.table），供负例核对 written_tables。"""
    return _spec(kind)[0]


def _pos(doc_id: int | str) -> str:
    text = str(doc_id)
    if _POS.fullmatch(text) is None:
        raise ValueError("单据 id 不合法")
    return text


def _nonneg(value: int | str) -> str:
    text = str(value)
    if _NONNEG.fullmatch(text) is None:
        raise ValueError("主键下界不合法")
    return text


def max_id_sql(kind: str) -> str:
    """当前最大主键（空表返回 0），供负例核对无新增行。"""
    head, col, _body, _fk = _spec(kind)
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), ISNULL(MAX({col}), 0)) AS v\nFROM {head};\n"


def count_after_sql(kind: str, after_id: int | str) -> str:
    """主键大于 after_id 的表头与表体行数（head|lines），负例须为 0|0。"""
    head, col, body, fk = _spec(kind)
    safe = _nonneg(after_id)
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT N'ROW:' + CONVERT(varchar(12), (SELECT COUNT(*) FROM {head} WHERE {col} > {safe}))"
        f" + N'|' + CONVERT(varchar(12), (SELECT COUNT(*) FROM {body} WHERE {fk} > {safe})) AS v;\n"
    )


def doc_exists_sql(kind: str, doc_id: int | str) -> str:
    """指定主键的表头与表体行数（head|lines）。"""
    head, col, body, fk = _spec(kind)
    safe = _pos(doc_id)
    return (
        "SET NOCOUNT ON;\n"
        f"SELECT N'ROW:' + CONVERT(varchar(12), (SELECT COUNT(*) FROM {head} WHERE {col} = {safe}))"
        f" + N'|' + CONVERT(varchar(12), (SELECT COUNT(*) FROM {body} WHERE {fk} = {safe})) AS v;\n"
    )


def dispatch_memo_sql(doc_id: int | str) -> str:
    """发货单表头 cMemo。"""
    safe = _pos(doc_id)
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + ISNULL(LTRIM(RTRIM(cMemo)), N'') AS v\nFROM dbo.DispatchList WHERE DLID = {safe};\n"
