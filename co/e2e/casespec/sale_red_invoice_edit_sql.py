"""红字销售发票先开票新增与修改（sale_red_invoice_edit）的回读 SQL。

回读只读；临时改写只动 must_so_set_sql 的两个销售选项（带原值作条件，回改动行数）。标识符是常量，扩展自定义项列名只收
chdefineN / cbdefineN（1–99），id 只接受正整数（safe_id）。
"""

from __future__ import annotations

import re

from co.e2e.casespec.stock_misc_sql import safe_id

_COL = re.compile(r"c[hb]define[1-9]\d?")
_HEAD = "SaleBillVouch_extradefine"
_BODY = "SaleBillVouchs_extradefine"
MUST_SO = "bMustSO_ptxs"
MUST_SO_BACK = "bMustSO_thbydd"
_VALUE = re.compile(r"[A-Za-z0-9]{0,10}")
_TEXT = "ISNULL(LTRIM(RTRIM(CONVERT(nvarchar(20), cValue))), N'')"


def _row(expr: str, tail: str = "") -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + tail + ";\n"


def _option(name: str) -> str:
    if name not in (MUST_SO, MUST_SO_BACK):
        raise ValueError("只读写「普通销售必有订单」「退货必有订单」两个选项")
    return f"cSysID = N'SA' AND cName = N'{name}'"


def must_so_sql(name: str) -> str:
    """选项行数|选项值。"""
    return _row(f"CONVERT(varchar(4), COUNT(*)) + N'|' + ISNULL(MAX({_TEXT}), N'')", f"FROM dbo.AccInformation WHERE {_option(name)}")


def must_so_set_sql(name: str, new: str, old: str) -> str:
    """把选项从 old 改成 new（只改值等于 old 的那一行）；一行：改动行数。"""
    if not all(_VALUE.fullmatch(text) for text in (new, old)):
        raise ValueError("选项值只能是 10 个以内的字母数字")
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.AccInformation SET cValue = N'{new}' WHERE {_option(name)} AND {_TEXT} = N'{old}';\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def code_sql(inv: str) -> str:
    """发票号。"""
    return _row("LTRIM(RTRIM(h.cSBVCode))", f"FROM dbo.SaleBillVouch AS h WHERE h.SBVID = {safe_id(inv)}")


def red_line_sql(inv: str) -> str:
    """发票第一行 AutoID。"""
    return _row("CONVERT(varchar(20), MIN(b.AutoID))", f"FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = {safe_id(inv)}")


def red_edit_sql(inv: str) -> str:
    """bReturnFlag|iDisp|数量合计|价税合计|蓝字行 iSBVID|备注（用例的发票只有一行）。"""
    expr = (
        "CONVERT(varchar(5), CONVERT(int, ISNULL(h.bReturnFlag, 0))) + N'|' + CONVERT(varchar(5), CONVERT(int, ISNULL(h.iDisp, 0)))"
        " + N'|' + CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL(b.iQuantity, 0)))"
        " + N'|' + CONVERT(varchar(40), CONVERT(decimal(18,2), ISNULL(b.iSum, 0)))"
        " + N'|' + CONVERT(varchar(20), ISNULL(b.iSBVID, 0)) + N'|' + ISNULL(h.cMemo, N'')"
    )
    tail = f"FROM dbo.SaleBillVouch AS h JOIN dbo.SaleBillVouchs AS b ON b.SBVID = h.SBVID WHERE h.SBVID = {safe_id(inv)}"
    return _row(expr, tail)


def _first_col(table: str, prefix: str) -> str:
    return (
        "ISNULL((SELECT TOP (1) c.COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS AS c"
        f" WHERE c.TABLE_NAME = N'{table}' AND c.COLUMN_NAME LIKE N'{prefix}define[1-9]%'"
        " AND c.DATA_TYPE = N'nvarchar' AND c.CHARACTER_MAXIMUM_LENGTH >= 10 ORDER BY c.ORDINAL_POSITION), N'')"
    )


def extra_cols_sql() -> str:
    """表头、表体扩展自定义项各一列文本列：chdefineN|cbdefineN，没有给空。"""
    return _row(f"LOWER({_first_col(_HEAD, 'ch')}) + N'|' + LOWER({_first_col(_BODY, 'cb')})")


def _count(table: str, key: str, ref: str, where: str) -> str:
    return f"(SELECT COUNT(*) FROM dbo.{table} AS e WHERE e.{key} = {safe_id(ref)}{where})"


def extra_rows_sql(inv: str, line: str, text: str, cols: tuple[str, ...]) -> str:
    """扩展自定义项行数（表头按 SBVID、表体按 AutoID）。只查 cols 所在的表（账套可能没建扩展表）；给 text 时只数该列等于 text 的行。"""
    parts = []
    for table, key, ref, mark in ((_HEAD, "SBVID", inv, "ch"), (_BODY, "AutoID", line, "cb")):
        named = [col for col in cols if col.startswith(mark)]
        if not named:
            continue
        if _COL.fullmatch(named[0]) is None or (text and not text.isalnum()):
            raise ValueError("扩展自定义项列名或文本无效")
        parts.append(_count(table, key, ref, f" AND e.{named[0]} = N'{text}'" if text else ""))
    return _row("CONVERT(varchar(20), " + (" + ".join(parts) or "0") + ")")


def red_invoice_edit_samples() -> list[tuple[str, str]]:
    return [
        ("must-so", must_so_sql(MUST_SO)),
        ("must-so-set", must_so_set_sql(MUST_SO_BACK, "TRUE", "FALSE")),
        ("red-edit-code", code_sql("1")),
        ("red-edit-line", red_line_sql("1")),
        ("red-edit-shape", red_edit_sql("1")),
        ("red-edit-cols", extra_cols_sql()),
        ("red-edit-rows", extra_rows_sql("1", "2", "E2E", ("chdefine1", "cbdefine2"))),
        ("red-edit-gone", extra_rows_sql("1", "2", "", ("chdefine1", "cbdefine2"))),
    ]
