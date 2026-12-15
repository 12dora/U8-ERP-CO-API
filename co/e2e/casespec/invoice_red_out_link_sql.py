"""销售发票退货行关联红字销售出库行（sale-invoice-red-out-link）的 SQL。

id 只接受正整数（safe_id），数量只接受有限十进制数（_safe_dec / _safe_pos_dec）。
pin_client_out_sql 用于把新建退货行的 DispatchLists.isaleoutid 写成原蓝字出库行 AutoID，
复现 U8 客户端「参照原发货单生成退货单」时的表数据（桥的 SaleReturnLine 会清掉它）。
sim_old_* 用于子用例 (e) 在演练账套上模拟生产旧逻辑错票的库表状态，以验证桥删除该错票能否正确恢复原出库行。
"""

from __future__ import annotations

import re
from decimal import Decimal

from co.e2e.casespec.stock_misc_sql import safe_id

_DEC = re.compile(r"^-?[0-9]{1,12}(?:\.[0-9]{1,6})?\Z")


def _safe_dec(raw: str) -> str:
    if _DEC.fullmatch(raw or "") is None:
        raise ValueError("数量不合法")
    return raw


def _safe_pos_dec(raw: str) -> str:
    text = _safe_dec(raw)
    if Decimal(text) <= 0:
        raise ValueError("退货数量须大于 0")
    return text


def out_line_sql(dl_line: str, red: bool) -> str:
    """发货 / 退货行对应的第一条同方向销售出库行：AutoID|出库单 ID|出库单号|fSettleQty|iQuantity。"""
    sign = "< 0" if red else "> 0"
    return (
        "SET NOCOUNT ON;\n"
        "SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), r.AutoID) + N'|' + CONVERT(varchar(20), r.ID)\n"
        "  + N'|' + LTRIM(RTRIM(h.cCode))\n"
        "  + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 4), ISNULL(r.fSettleQty, 0)))\n"
        "  + N'|' + CONVERT(varchar(40), CONVERT(decimal(28, 4), r.iQuantity)) AS v\n"
        "FROM dbo.rdrecords32 AS r JOIN dbo.rdrecord32 AS h ON h.ID = r.ID\n"
        f"WHERE r.iDLsID = {safe_id(dl_line)} AND ISNULL(r.iQuantity, 0) {sign}\n"
        "ORDER BY r.AutoID;\n"
    )


def pin_client_out_sql(ret_line: str, orig_out_line: str) -> str:
    """模拟 U8 客户端生成退货单：把原蓝字出库行 AutoID 写进退货行 DispatchLists.isaleoutid，返回受影响行数。"""
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.DispatchLists SET isaleoutid = {safe_id(orig_out_line)} WHERE iDLsID = {safe_id(ret_line)};\n"
        "SELECT N'ROW:' + CONVERT(varchar(20), @@ROWCOUNT) AS v;\n"
    )


def disp_out_id_sql(dl_line: str) -> str:
    """读取退货行 DispatchLists.isaleoutid（NULL 返回空串），确认每次开票前客户端抄来的原蓝字出库行仍在。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + ISNULL(CONVERT(varchar(20), isaleoutid), N'') AS v\n"
        f"FROM dbo.DispatchLists WHERE iDLsID = {safe_id(dl_line)};\n"
    )


def out_settled_raw_sql(out_line: str) -> str:
    """读取销售出库行 fSettleQty 原始值（NULL 返回空串，用于子用例 (e) 还原红字出库行开票前的原值）。"""
    return (
        "SET NOCOUNT ON;\n"
        "SELECT N'ROW:' + ISNULL(CONVERT(varchar(40), CONVERT(decimal(28, 4), fSettleQty)), N'') AS v\n"
        f"FROM dbo.rdrecords32 WHERE AutoID = {safe_id(out_line)};\n"
    )


def sim_old_inv_row_sql(inv: str, ret_line: str, orig_out_line: str) -> str:
    """模拟生产旧逻辑错票的库表状态：把发票退货行 isaleoutid 改指原蓝字出库行、cbsaleout 置 NULL，返回受影响行数。"""
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.SaleBillVouchs SET isaleoutid = {safe_id(orig_out_line)}, cbsaleout = NULL\n"
        f"WHERE SBVID = {safe_id(inv)} AND iDLsID = {safe_id(ret_line)};\n"
        "SELECT N'ROW:' + CONVERT(varchar(20), @@ROWCOUNT) AS v;\n"
    )


def sim_old_red_out_sql(red_out_line: str, pre_settled: str) -> str:
    """模拟生产旧逻辑错票的库表状态：把红字出库行 fSettleQty 还原为开票前读到的原值（NULL 或数值），返回受影响行数。"""
    val = "NULL" if pre_settled == "" else _safe_dec(pre_settled)
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.rdrecords32 SET fSettleQty = {val} WHERE AutoID = {safe_id(red_out_line)};\n"
        "SELECT N'ROW:' + CONVERT(varchar(20), @@ROWCOUNT) AS v;\n"
    )


def sim_old_orig_out_sql(orig_out_line: str, ret_qty: str) -> str:
    """模拟生产旧逻辑错票的库表状态：把原蓝字出库行 fSettleQty 扣减本次退货数量（复现旧 U8 Save 误扣），返回受影响行数。"""
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.rdrecords32 SET fSettleQty = ISNULL(fSettleQty, 0) - {_safe_pos_dec(ret_qty)}\n"
        f"WHERE AutoID = {safe_id(orig_out_line)};\n"
        "SELECT N'ROW:' + CONVERT(varchar(20), @@ROWCOUNT) AS v;\n"
    )


def invoice_red_out_link_samples() -> list[tuple[str, str]]:
    return [
        ("irol-out-blue", out_line_sql("100", False)),
        ("irol-out-red", out_line_sql("100", True)),
        ("irol-pin-client-out", pin_client_out_sql("101", "201")),
        ("irol-disp-out-id", disp_out_id_sql("101")),
        ("irol-out-settled-raw", out_settled_raw_sql("202")),
        ("irol-sim-old-inv-row", sim_old_inv_row_sql("301", "101", "201")),
        ("irol-sim-old-red-out-null", sim_old_red_out_sql("202", "")),
        ("irol-sim-old-red-out-val", sim_old_red_out_sql("202", "0.0000")),
        ("irol-sim-old-orig-out", sim_old_orig_out_sql("201", "1")),
    ]
