"""purchase-requisition-currency-link 的 SQL：回读（标识都是整数），和存货订单跟踪开关的读、临时改写。"""

from __future__ import annotations

from co.e2e.casespec.close_more_sql import PLAIN_PURCHASE
from co.e2e.casespec.flip_util import nliteral

_FLAG = "ISNULL(CONVERT(varchar(1), bTrackSaleBill), 'N')"


def _inventory(code: str) -> str:
    return "cInvCode = " + nliteral(code, 60)


def tracked_seed_sql(other: str) -> str:
    """打开订单跟踪后按订单行跟踪的可采购存货（需求跟踪方式未设或为 2），不取 other。"""
    return (
        "SELECT TOP 1 N'ROW:' + CONVERT(nvarchar(60), i.cInvCode) FROM dbo.Inventory AS i "
        "LEFT JOIN dbo.Inventory_Sub AS s ON s.cInvSubCode = i.cInvCode "
        f"WHERE {PLAIN_PURCHASE} AND ISNULL(NULLIF(s.iRequireTrackStyle, 0), 2) = 2 "
        f"AND i.cInvCode <> {nliteral(other, 60)} ORDER BY i.cInvCode"
    )


def track_sql(inv: str) -> str:
    """订单跟踪开关原值：0、1，空值为 N。"""
    return f"SELECT N'ROW:' + {_FLAG} FROM dbo.Inventory WHERE {_inventory(inv)}"


def track_set_sql(inv: str, new: str) -> str:
    """把订单跟踪开关改成 new（track_sql 的取值；只改值不同的那一行）；一行：<改动行数>。"""
    if new not in ("0", "1", "N"):
        raise ValueError(f"订单跟踪开关取值不正确：{new!r}")
    value = "NULL" if new == "N" else new
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.Inventory SET bTrackSaleBill = {value} "
        f"WHERE {_inventory(inv)} AND {_FLAG} <> '{new}';\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def style_sql(inv: str) -> str:
    """需求跟踪方式原值，空值为 N；存货没有子表行时查不到。"""
    return (
        "SELECT N'ROW:' + ISNULL(CONVERT(varchar(6), iRequireTrackStyle), 'N') FROM dbo.Inventory_Sub "
        f"WHERE cInvSubCode = {nliteral(inv, 60)}"
    )


def style_set_sql(inv: str, new: str) -> str:
    """改需求跟踪方式（style_sql 的取值）；一行：<改动行数>。"""
    if new != "N" and not new.isdigit():
        raise ValueError(f"需求跟踪方式取值不正确：{new!r}")
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.Inventory_Sub SET iRequireTrackStyle = {'NULL' if new == 'N' else new} "
        f"WHERE cInvSubCode = {nliteral(inv, 60)};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def order_code_sql(order_line: int) -> str:
    return (
        "SELECT N'ROW:' + m.cSOCode FROM dbo.SO_SODetails d JOIN dbo.SO_SOMain m ON m.ID=d.ID "
        f"WHERE d.iSOsID={int(order_line)}"
    )


def order_line_sql(so: int) -> str:
    return f"SELECT TOP 1 N'ROW:' + CONVERT(nvarchar(20), iSOsID) FROM dbo.SO_SODetails WHERE ID={int(so)} ORDER BY iSOsID"


def line_sql(doc: int, row_no: int) -> str:
    return (
        "SELECT N'ROW:' + CONVERT(nvarchar(20), AutoID) FROM dbo.PU_AppVouchs "
        f"WHERE ID={int(doc)} AND ivouchrowno={int(row_no)}"
    )


def money_sql(line: int) -> str:
    """币种 | 汇率 | 原币价税合计 | 本币价税合计。"""
    return (
        "SELECT N'ROW:' + ISNULL(cexch_name, N'') + N'|' + CONVERT(nvarchar(30), CONVERT(decimal(18,6), iExchRate)) + N'|' "
        "+ CONVERT(nvarchar(30), CONVERT(decimal(18,2), iOriSum)) + N'|' + CONVERT(nvarchar(30), CONVERT(decimal(18,2), fMoney)) "
        f"FROM dbo.PU_AppVouchs WHERE AutoID={int(line)}"
    )


def link_sql(line: int) -> str:
    """跟踪方式 | 订单行 | 订单号 | 行号。"""
    return (
        "SELECT N'ROW:' + CONVERT(nvarchar(10), ISNULL(SoType, 0)) + N'|' + ISNULL(SoDId, N'') + N'|' "
        "+ ISNULL(csocode, N'') + N'|' + ISNULL(CONVERT(nvarchar(20), irowno), N'') "
        f"FROM dbo.PU_AppVouchs WHERE AutoID={int(line)}"
    )


def want_link_sql(order_line: int) -> str:
    return (
        "SELECT N'ROW:1|' + CONVERT(nvarchar(20), d.iSOsID) + N'|' + m.cSOCode + N'|' "
        "+ ISNULL(CONVERT(nvarchar(20), d.iRowNo), N'') "
        f"FROM dbo.SO_SODetails d JOIN dbo.SO_SOMain m ON m.ID=d.ID WHERE d.iSOsID={int(order_line)}"
    )


def order_head_sql(order: int) -> str:
    """订单表头自定义项 1 | 首行跟踪方式 | 首行订单行。"""
    return (
        "SELECT TOP 1 N'ROW:' + ISNULL(h.cDefine1, N'') + N'|' + CONVERT(nvarchar(10), ISNULL(d.SoType, 0)) + N'|' "
        "+ ISNULL(d.SoDId, N'') FROM dbo.PO_Pomain h JOIN dbo.PO_Podetails d ON d.POID=h.POID "
        f"WHERE h.POID={int(order)}"
    )


def po_app_fx_samples() -> list[tuple[str, str]]:
    return [
        ("paf-track", track_sql("A0001")),
        ("paf-track-seed", tracked_seed_sql("A0002")),
        ("paf-track-set", track_set_sql("A0001", "1")),
        ("paf-track-restore", track_set_sql("A0001", "N")),
        ("paf-style", style_sql("A0001")),
        ("paf-style-set", style_set_sql("A0001", "1")),
        ("paf-style-restore", style_set_sql("A0001", "N")),
        ("paf-order-code", order_code_sql(100)),
        ("paf-order-line", order_line_sql(100)),
        ("paf-line", line_sql(100, 1)),
        ("paf-money", money_sql(100)),
        ("paf-link", link_sql(100)),
        ("paf-want-link", want_link_sql(100)),
        ("paf-order-head", order_head_sql(100)),
    ]
