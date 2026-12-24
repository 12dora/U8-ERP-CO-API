"""蓝字销售发票生单指定汇率 iexchrate（invoice_rate）的回读 SQL。

只读；标识符是常量，id 只接受正整数（safe_id）再拼进 SQL。存货、客户沿用 dispatch_add_sql.pick_sql，
累计开票、发票行数、删除核对沿用 invoice_multi_sql、invoice_sum_sql、sale_blue_red_sql。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id

# 原币列、本币列成对，顺序与 invoice_rate.Line 一致。
_LINE_COLS = (
    "b.iQuantity", "b.iTaxUnitPrice", "b.iUnitPrice", "b.iMoney", "b.iTax", "b.iSum",
    "b.iNatUnitPrice", "b.iNatMoney", "b.iNatTax", "b.iNatSum",
)


def _dec(expr: str) -> str:
    return f"ISNULL(CONVERT(varchar(40), CONVERT(decimal(28,6), {expr})), N'')"


def head_sql(table: str, key: str, doc: str) -> str:
    """单据表头：币种|汇率。"""
    if (table, key) not in (("DispatchList", "DLID"), ("SaleBillVouch", "SBVID")):
        raise ValueError("表名不合法")
    expr = "ISNULL(h.cexch_name, N'') + N'|' + " + _dec("h.iExchRate")
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {expr} AS v\nFROM dbo.{table} AS h WHERE h.{key} = {safe_id(doc)};\n"


def lines_sql(inv: str) -> str:
    """发票每一行：数量|含税单价|无税单价|无税金额|税额|价税合计|本币单价|本币无税金额|本币税额|本币价税合计。"""
    expr = " + N'|' + ".join(_dec(col) for col in _LINE_COLS)
    frm = f"FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = {safe_id(inv)} ORDER BY b.AutoID"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def invoice_rate_samples() -> list[tuple[str, str]]:
    return [
        ("ir-disp-head", head_sql("DispatchList", "DLID", "100")),
        ("ir-inv-head", head_sql("SaleBillVouch", "SBVID", "101")),
        ("ir-lines", lines_sql("101")),
    ]
