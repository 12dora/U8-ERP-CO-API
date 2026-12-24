"""修改时改单号（keep_code）的回读 SQL：编号规则、单号与系统条码、别的单据的单号。

只读；表名、列名、卡片号是常量（按类型查表），id 只接受正整数（safe_id）再拼进 SQL。
销售出库单 rdrecord32 / rdrecords32（主键 ID，审核人 cHandler，卡片 0303），发货单 DispatchList / DispatchLists
（主键 DLID，审核人 cVerifier，卡片 01），销售发票 SaleBillVouch / SaleBillVouchs（主键 SBVID，复核人 cChecker，
专用发票 26 卡片 07，普通发票 27 卡片 13：这两个函数的 card 参数）。发票的单号按发票类型唯一，别的单据的单号也只在同类型里取。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id

# 类型 → 表头表、表体表、主键（表体外键同名）、单号列、审核人列、编号规则卡片。
_KINDS = {
    "sale_out": ("rdrecord32", "rdrecords32", "ID", "cCode", "cHandler", "0303"),
    "dispatch": ("DispatchList", "DispatchLists", "DLID", "cDLCode", "cVerifier", "01"),
    "sale_invoice": ("SaleBillVouch", "SaleBillVouchs", "SBVID", "cSBVCode", "cChecker", "07"),
}
# 类型 → 表体行主键列、金额列。
_LINES = {"sale_out": ("AutoID", "iPrice"), "dispatch": ("iDLsID", "iSum"), "sale_invoice": ("AutoID", "iSum")}


# 销售发票类型 → 编号规则卡片。
INVOICE_CARDS = {"26": "07", "27": "13"}


def _card(kind: str, invoice_type: str) -> str:
    return INVOICE_CARDS[invoice_type] if kind == "sale_invoice" and invoice_type else _spec(kind)[5]


def _spec(kind: str) -> tuple[str, str, str, str, str, str]:
    if kind not in _KINDS:
        raise ValueError("单据类型不合法")
    return _KINDS[kind]


def _txt(expr: str) -> str:
    return f"ISNULL(LTRIM(RTRIM(CONVERT(nvarchar(200), {expr}))), N'')"


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def rule_sql(kind: str, invoice_type: str = "") -> str:
    """该类型的编号规则：bAllowHandWork|bRepeatReDo（0 / 1）。没有规则行时没有行。"""
    card = _card(kind, invoice_type)
    expr = "CONVERT(varchar(5), ISNULL(n.bAllowHandWork, 0)) + N'|' + CONVERT(varchar(5), ISNULL(n.bRepeatReDo, 0))"
    return _one(expr, f"FROM dbo.VoucherNumber AS n WHERE n.CardNumber = N'{card}'")


def head_sql(kind: str, doc: str) -> str:
    """单据表头：单号|审核人（空为未审核）|表头系统条码（条码自己含「|」，放最后，按前两个「|」切）。单据不在时没有行。"""
    head, _body, key, code, verifier, _card = _spec(kind)
    expr = f"{_txt('h.' + code)} + N'|' + {_txt('h.' + verifier)} + N'|' + {_txt('h.csysbarcode')}"
    return _one(expr, f"FROM dbo.{head} AS h WHERE h.{key} = {safe_id(doc)}")


def line_bars_sql(kind: str, doc: str) -> str:
    """单据表体每一行的系统条码 cbsysbarcode（按行主键）。"""
    _head, body, key, _code, _verifier, _card = _spec(kind)
    line = _LINES[kind][0]
    return _one(_txt("b.cbsysbarcode"), f"FROM dbo.{body} AS b WHERE b.{key} = {safe_id(doc)} ORDER BY b.{line}")


def other_code_sql(kind: str, doc: str) -> str:
    """同表另一张单据的单号（只含字母、数字、. _ -，最长 30），拿来测已占用；没有时没有行。"""
    head, _body, key, code, _verifier, _card = _spec(kind)
    same = f" AND h.cVouchType = (SELECT m.cVouchType FROM dbo.{head} AS m WHERE m.{key} = {safe_id(doc)})" if kind == "sale_invoice" else ""
    frm = (
        f"FROM dbo.{head} AS h WHERE h.{key} <> {safe_id(doc)} AND LEN(h.{code}) BETWEEN 1 AND 30"
        f" AND h.{code} NOT LIKE N'%[^0-9A-Za-z._-]%'{same} ORDER BY h.{key} DESC"
    )
    return "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + " + _txt("h." + code) + " AS v\n" + frm + ";\n"


def history_sql(kind: str, invoice_type: str = "") -> str:
    """该类型编号规则卡片的编号历史：每个种子一行 种子|已取到的流水号（按种子）。"""
    card = _card(kind, invoice_type)
    expr = "ISNULL(h.cSeed, N'') + N'|' + CONVERT(varchar(40), h.cNumber)"
    return _one(expr, f"FROM dbo.VoucherHistory AS h WHERE h.CardNumber = N'{card}' ORDER BY h.cSeed")


def lines_sql(kind: str, doc: str) -> str:
    """单据表体每一行：行主键|数量|金额列（出库单 iPrice，发货单、发票 iSum）（按行主键），改单号前后比较。"""
    _head, body, key, _code, _verifier, _card = _spec(kind)
    line, money = _LINES[kind]
    expr = (
        f"CONVERT(varchar(20), b.{line}) + N'|' + CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL(b.iQuantity, 0)))"
        f" + N'|' + CONVERT(varchar(40), CONVERT(decimal(18,2), ISNULL(b.{money}, 0)))"
    )
    return _one(expr, f"FROM dbo.{body} AS b WHERE b.{key} = {safe_id(doc)} ORDER BY b.{line}")


def out_source_code_sql(out: str) -> str:
    """出库单记下的来源发货单号：表头 cBusCode|各行 cbdlcode（去重，逗号分隔）。"""
    doc = safe_id(out)
    lines = (
        "ISNULL(STUFF((SELECT DISTINCT N',' + LTRIM(RTRIM(b.cbdlcode)) FROM dbo.rdrecords32 AS b"
        f" WHERE b.ID = {doc} FOR XML PATH(N'')), 1, 1, N''), N'')"
    )
    return _one(_txt("h.cBusCode") + " + N'|' + " + lines, f"FROM dbo.rdrecord32 AS h WHERE h.ID = {doc}")


def invoice_ar_sql(doc: str) -> str:
    """应收往来明细里按发票现在的类型和单号能找到的原始行数。"""
    detail = (
        "(SELECT COUNT(*) FROM dbo.Ar_Detail AS d WHERE d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode"
        " AND d.cProcStyle = d.cVouchType)"
    )
    return _one(f"CONVERT(varchar(20), {detail})", f"FROM dbo.SaleBillVouch AS h WHERE h.SBVID = {safe_id(doc)}")


def keep_code_samples() -> list[tuple[str, str]]:
    return [
        ("keep-rule-out", rule_sql("sale_out")),
        ("keep-rule-dl", rule_sql("dispatch")),
        ("keep-head-out", head_sql("sale_out", "101")),
        ("keep-head-dl", head_sql("dispatch", "102")),
        ("keep-bars-out", line_bars_sql("sale_out", "101")),
        ("keep-bars-dl", line_bars_sql("dispatch", "102")),
        ("keep-other-out", other_code_sql("sale_out", "101")),
        ("keep-other-dl", other_code_sql("dispatch", "102")),
        ("keep-history-out", history_sql("sale_out")),
        ("keep-lines-dl", lines_sql("dispatch", "102")),
        ("keep-rule-inv", rule_sql("sale_invoice")),
        ("keep-rule-inv27", rule_sql("sale_invoice", "27")),
        ("keep-history-inv27", history_sql("sale_invoice", "27")),
        ("keep-head-inv", head_sql("sale_invoice", "103")),
        ("keep-bars-inv", line_bars_sql("sale_invoice", "103")),
        ("keep-other-inv", other_code_sql("sale_invoice", "103")),
        ("keep-lines-inv", lines_sql("sale_invoice", "103")),
        ("keep-inv-ar", invoice_ar_sql("103")),
        ("keep-out-source", out_source_code_sql("101")),
    ]
