"""整条业务链用例（chain_*）的挑单、账套条件和回读 SQL。只读。

Watch 是一组被观察的列：一行 ROW:<名字>|<列 1>|<列 2>…，数量和金额一律 decimal(28,4)，标志为 0 / 1；全部是聚合查询，
单据不在时各列为 0，所以撤回之后也读得到。batch_sql 把一批观察合成一次查询。
表名、列名是常量；id 只接受正整数（safe_id），往来单位、单号、科目按字符串字面量转义（literal），日期只接受 yyyy-MM-dd。
"""

from __future__ import annotations

import re
from typing import NamedTuple

from co.e2e import subjects
from co.e2e.account_values import HOME_SQL, literal
from co.e2e.casespec.arap_gen_sql import _PLAIN, _cb_where, _settle
from co.e2e.casespec.refund_voucher_sql import safe_pz
from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import _pin_inv, _pin_source, _sale_inv, _so_template

_DAY = re.compile(r"^([0-9]{4})-([0-9]{2})-[0-9]{2}\Z")
# 侧 → (明细表, 正常方向的余额列, 反方向的余额列, 凭证上的往来列, 收付款单类型)。
_SIDES = {
    "AR": ("Ar_Detail", "iDAmount", "iCAmount", "ccus_id", "48"),
    "AP": ("Ap_Detail", "iCAmount", "iDAmount", "csup_id", "49"),
}
# 侧 → 该链用到的模块的结账标志（总账是 bflag）。
_CLOSE_FLAGS = {"AR": ("bflag_SA", "bflag_ST", "bflag_AR", "bflag"), "AP": ("bflag_PU", "bflag_ST", "bflag_AP", "bflag")}
# 侧 → ((对方科目设置的列, 基本科目设置的 cNote_f), …)：收入 / 采购科目、税金科目。口径同桥 ArapVoucherAcct。
_ACCOUNTS = {
    "AR": (("cSaIncomeCode", "xssrkm"), ("cYjzzsCode", "xssjkm")),
    "AP": (("cPuCode", "cgkm"), ("cPuTaxCode", "cgsjkm")),
}
READY_COLS = 6


class Watch(NamedTuple):
    name: str
    columns: tuple[str, ...]
    query: str


def _side(flag: str) -> tuple[str, str, str, str, str]:
    if flag not in _SIDES:
        raise ValueError("flag 只能是 AR 或 AP")
    return _SIDES[flag]


def _num(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(28, 4), ISNULL({expr}, 0)))"


def _filled(col: str) -> str:
    return f"LTRIM(RTRIM(ISNULL({col}, N''))) <> N''"


def _flag(col: str) -> str:
    """审核人之类的列填了为 1。"""
    return f"MAX(CASE WHEN {_filled(col)} THEN 1 ELSE 0 END)"


def _watch(name: str, cols: dict[str, str], frm: str) -> Watch:
    expr = " + N'|' + ".join(_num(value) for value in cols.values())
    return Watch(name, tuple(cols), f"SELECT N'ROW:{name}|' + {expr} AS v\n{frm};")


def batch_sql(watches: list[Watch]) -> str:
    return "SET NOCOUNT ON;\n" + "\n".join(item.query for item in watches) + "\n"


def _one(expr: str, frm: str = "") -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v" + ("\n" + frm if frm else "") + ";\n"


# ---- 销售和库存单据 ----


def so_watch(line: str) -> Watch:
    cols = {"qty": "SUM(d.iQuantity)", "audited": _flag("h.cVerifier"), "shipped": "SUM(d.iFHQuantity)",
            "returned": "SUM(d.fretquantity)", "invoiced": "SUM(d.iKPQuantity)"}
    return _watch("so", cols, f"FROM dbo.SO_SODetails AS d JOIN dbo.SO_SOMain AS h ON h.ID = d.ID WHERE d.iSOsID = {safe_id(line)}")


def dispatch_watch(name: str, line: str) -> Watch:
    """发货单或退货单的一行：累计出库、开票，被退回的数量（全部、按已开票）。"""
    cols = {"qty": "SUM(x.iQuantity)", "audited": _flag("h.cVerifier"), "out": "SUM(x.fOutQuantity)",
            "invoiced": "SUM(x.iSettleQuantity)", "returned": "SUM(x.iRetQuantity)", "returned_billed": "SUM(x.fretqtyykp)"}
    frm = f"FROM dbo.DispatchLists AS x JOIN dbo.DispatchList AS h ON h.DLID = x.DLID WHERE x.iDLsID = {safe_id(line)}"
    return _watch(name, cols, frm)


def out_watch(name: str, doc: int) -> Watch:
    cols = {"qty": "SUM(b.iQuantity)", "audited": _flag("h.cHandler"), "invoiced": "SUM(b.fSettleQty)"}
    return _watch(name, cols, f"FROM dbo.rdrecords32 AS b JOIN dbo.rdrecord32 AS h ON h.ID = b.ID WHERE h.ID = {safe_id(str(doc))}")


def sale_invoice_watch(name: str, doc: int) -> Watch:
    """total / home：原币、本币价税合计。"""
    cols = {"qty": "SUM(b.iQuantity)", "audited": _flag("h.cChecker"), "ar_audited": _flag("h.cVerifier"),
            "total": "SUM(b.iSum)", "home": "SUM(b.iNatSum)"}
    frm = f"FROM dbo.SaleBillVouchs AS b JOIN dbo.SaleBillVouch AS h ON h.SBVID = b.SBVID WHERE h.SBVID = {safe_id(str(doc))}"
    return _watch(name, cols, frm)


def stock_watch(wh: str, inv: str) -> Watch:
    frm = f"FROM dbo.CurrentStock AS c WHERE c.cWhCode = {literal(wh)} AND c.cInvCode = {literal(inv)}"
    return _watch("stock", {"qty": "SUM(c.iQuantity)"}, frm)


# ---- 采购单据 ----


def po_watch(line: int) -> Watch:
    """received：直接入库记 iReceivedQTY，经到货单入库记 freceivedqty，取两者之和。"""
    cols = {"qty": "SUM(d.iQuantity)", "audited": _flag("h.cVerifier"), "arrived": "SUM(d.iArrQTY)",
            "received": "SUM(ISNULL(d.iReceivedQTY, 0) + ISNULL(d.freceivedqty, 0))", "invoiced": "SUM(d.iInvQTY)",
            "returned": "SUM(d.fPoRetQuantity)"}
    frm = f"FROM dbo.PO_Podetails AS d JOIN dbo.PO_Pomain AS h ON h.POID = d.POID WHERE d.ID = {safe_id(str(line))}"
    return _watch("po", cols, frm)


def arrival_watch(name: str, line: int) -> Watch:
    cols = {"qty": "SUM(s.iQuantity)", "audited": _flag("h.cverifier"), "stocked": "SUM(s.fValidInQuan)",
            "returned": "SUM(s.fRetQuantity)"}
    frm = f"FROM dbo.PU_ArrivalVouchs AS s JOIN dbo.PU_ArrivalVouch AS h ON h.ID = s.ID WHERE s.Autoid = {safe_id(str(line))}"
    return _watch(name, cols, frm)


def purchase_in_watch(name: str, line: int) -> Watch:
    cols = {"qty": "SUM(b.iQuantity)", "audited": _flag("h.cHandler"), "invoiced": "SUM(b.iSumBillQuantity)",
            "settled": "SUM(b.iSQuantity)"}
    frm = f"FROM dbo.rdrecords01 AS b JOIN dbo.RdRecord01 AS h ON h.ID = b.ID WHERE b.AutoID = {safe_id(str(line))}"
    return _watch(name, cols, frm)


def purchase_invoice_watch(name: str, line: int) -> Watch:
    """settled：挂在这一行上的结算数量；dated：行上写了结算日期。"""
    ref = safe_id(str(line))
    settled = f"(SELECT SUM(s.iSVQuantity) FROM dbo.PurSettleVouchs AS s WHERE s.iBsID = {ref})"
    cols = {"qty": "SUM(b.iPBVQuantity)", "audited": _flag("h.cVerifier"), "ap_audited": _flag("h.cPBVVerifier"),
            "total": "SUM(b.iOriSum)", "home": "SUM(b.iSum)", "settled": settled,
            "dated": "SUM(CASE WHEN b.dSDate IS NULL THEN 0 ELSE 1 END)"}
    frm = f"FROM dbo.PurBillVouchs AS b JOIN dbo.PurBillVouch AS h ON h.PBVID = b.PBVID WHERE b.ID = {ref}"
    return _watch(name, cols, frm)


# ---- 往来 ----


def ledger_watch(flag: str, partner: str) -> Watch:
    """往来单位在这一侧的全部往来：审核登记行数、处理行数（核销、对冲）、已制单的登记行数、本币和原币余额，
    收付款单张数、应收应付单张数、总账凭证行数。结算行（iFlag 不小于 3）不算。"""
    table, plus, minus, column, _close = _side(flag)
    dw = literal(partner)
    own = f"FROM dbo.{table} AS d WHERE d.cFlag = N'{flag}' AND d.cDwCode = {dw} AND d.iFlag < 3"

    def pick(expr: str, more: str = "") -> str:
        return f"(SELECT {expr} {own}{more})"

    cols = {
        "docs": pick("COUNT(*)", " AND d.cProcStyle = d.cVouchType"),
        "procs": pick("COUNT(*)", " AND ISNULL(d.cProcStyle, N'') <> d.cVouchType"),
        "vouchered": pick("COUNT(*)", " AND d.cProcStyle = d.cVouchType AND " + _filled("d.cPZid")),
        "balance": pick(f"SUM(ISNULL(d.{plus}, 0) - ISNULL(d.{minus}, 0))"),
        "balance_fc": pick(f"SUM(ISNULL(d.{plus}_f, 0) - ISNULL(d.{minus}_f, 0))"),
        "closes": f"(SELECT COUNT(*) FROM dbo.Ap_CloseBill AS h WHERE h.cFlag = N'{flag}' AND h.cDwCode = {dw})",
        "bills": f"(SELECT COUNT(*) FROM dbo.Ap_Vouch AS h WHERE h.cFlag = N'{flag}' AND h.cDwCode = {dw})",
        "gl_rows": f"(SELECT COUNT(*) FROM dbo.GL_accvouch AS g WHERE g.{column} = {dw})",
    }
    return _watch("ledger", cols, "FROM (SELECT 1 AS one) AS t")


class DocNo(NamedTuple):
    """单据在往来明细里的类型和单号。"""

    vouch_type: str
    code: str


# 单据类型 → (表头表, 主键列, 类型列, 单号列)。
_HEADS = {
    "sale_invoice": ("SaleBillVouch", "SBVID", "cVouchType", "cSBVCode"),
    "purchase_invoice": ("PurBillVouch", "PBVID", "cPBVBillType", "cPBVCode"),
    "ar_receipt": ("Ap_CloseBill", "iID", "cVouchType", "cVouchID"),
    "ap_payment": ("Ap_CloseBill", "iID", "cVouchType", "cVouchID"),
    "ar_bill": ("Ap_Vouch", "Auto_ID", "cVouchType", "cVouchID"),
}


def doc_no_sql(kind: str, doc: int) -> str:
    """单据类型代码|单号。"""
    table, key, vouch_type, code = _HEADS[kind]
    expr = f"LTRIM(RTRIM(h.{vouch_type})) + N'|' + LTRIM(RTRIM(h.{code}))"
    return _one(expr, f"FROM dbo.{table} AS h WHERE h.{key} = {safe_id(str(doc))}")


def open_watch(name: str, flag: str, doc: DocNo) -> Watch:
    """一张单据的未核销余额（蓝字为正，红字为负）。"""
    table, plus, minus, _column, _close = _side(flag)
    frm = (
        f"FROM dbo.{table} AS d WHERE d.cFlag = N'{flag}' AND d.iFlag < 3 AND d.cCoVouchType = {literal(doc.vouch_type)}"
        f" AND d.cCoVouchID = {literal(doc.code)}"
    )
    cols = {"fc": f"SUM(ISNULL(d.{plus}_f, 0) - ISNULL(d.{minus}_f, 0))", "home": f"SUM(ISNULL(d.{plus}, 0) - ISNULL(d.{minus}, 0))"}
    return _watch(name, cols, frm)


def close_watch(name: str, doc: int) -> Watch:
    """收付款单：审核、已制单、表体未核销的原币余额。"""
    cols = {"audited": _flag("h.cCheckMan"), "vouchered": _flag("h.cPzID"), "open_fc": "SUM(b.iRAmt_f)"}
    frm = f"FROM dbo.Ap_CloseBill AS h JOIN dbo.Ap_CloseBills AS b ON b.iID = h.iID WHERE h.iID = {safe_id(str(doc))}"
    return _watch(name, cols, frm)


def control_sql(flag: str, doc: DocNo) -> str:
    """审核登记行上的往来科目。"""
    table = _side(flag)[0]
    frm = (
        f"FROM dbo.{table} AS d WHERE d.cFlag = N'{flag}' AND d.cVouchType = {literal(doc.vouch_type)}"
        f" AND d.cVouchID = {literal(doc.code)} AND d.cProcStyle = d.cVouchType AND d.iFlag < 3"
    )
    return _one("ISNULL(MAX(LTRIM(RTRIM(d.cCode))), N'')", frm)


VOUCHER_COLS = 8


def voucher_sql(flag: str, pz: str, partner: str, docs: tuple[DocNo, ...]) -> str:
    """凭证：行数|张数|借方合计|贷方合计|来源不是这些单据的行数|往来单位的行数|往来净额（正常方向，本币）|往来净额（原币）。"""
    _table, plus, _minus, column, _close = _side(flag)
    dw = literal(partner)
    own = " OR ".join(f"(g.coutbillsign = {literal(doc.vouch_type)} AND g.coutid = {literal(doc.code)})" for doc in docs)
    sign = "" if plus == "iDAmount" else "-"
    parts = (
        "CONVERT(varchar(12), COUNT(*))",
        "CONVERT(varchar(12), COUNT(DISTINCT CONVERT(varchar(4), g.iperiod) + g.csign + CONVERT(varchar(12), g.ino_id)))",
        _num("SUM(g.md)"),
        _num("SUM(g.mc)"),
        f"CONVERT(varchar(12), ISNULL(SUM(CASE WHEN g.coutsysname = N'{flag}' AND ({own}) THEN 0 ELSE 1 END), 0))",
        f"CONVERT(varchar(12), ISNULL(SUM(CASE WHEN g.{column} = {dw} THEN 1 ELSE 0 END), 0))",
        _num(f"{sign}SUM(CASE WHEN g.{column} = {dw} THEN ISNULL(g.md, 0) - ISNULL(g.mc, 0) ELSE 0 END)"),
        _num(f"{sign}SUM(CASE WHEN g.{column} = {dw} THEN ISNULL(g.md_f, 0) - ISNULL(g.mc_f, 0) ELSE 0 END)"),
    )
    return _one("\n  + N'|' + ".join(parts), f"FROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe_pz(pz)}'")


# ---- 写入之前的账套条件 ----


def _money_account(cur: str, alias: str) -> str:
    """科目核算币种：外币单据要该外币的科目，本位币单据要不核算外币的科目。"""
    if cur:
        return f"{alias}.cexch_name = {literal(cur)}"
    return f"ISNULL({alias}.cexch_name, N'') IN (N'', {HOME_SQL})"


def _account_set(flag: str, year: str, names: tuple[str, str]) -> str:
    column, note = names
    basic = ("cArCode", "R") if flag == "AR" else ("cApCode", "P")
    return (
        f"CASE WHEN EXISTS (SELECT 1 FROM dbo.AP_OppCodeSet AS o WHERE o.cFlag = N'{flag}' AND o.iyear = {year}"
        f" AND {_filled('o.' + column)}) OR EXISTS (SELECT 1 FROM dbo.Ap_InputCode AS i WHERE i.iyear = {year}"
        f" AND i.cFlag = N'{basic[1]}' AND i.cNote_f = N'{note}' AND {_filled('i.' + basic[0])}) THEN N'1' ELSE N'0' END"
    )


def ready_sql(flag: str, day: str, cur: str = "") -> str:
    """一行：本月已结账的模块数|该币种的往来受控末级科目数|有收入（采购）科目|有税金科目|未审核的收款单数（只在应收）|核销规则。

    科目设置只查有没有，不推具体取哪一行；未审核收款单的口径同桥取消核销的检查（U8 不许此时取消）。
    """
    found = _DAY.fullmatch(day or "")
    if found is None:
        raise ValueError("日期不合法")
    _side(flag)
    year, month = found.group(1), str(int(found.group(2)))
    closed = " + ".join(f"CASE WHEN ISNULL(m.{name}, 0) <> 0 THEN 1 ELSE 0 END" for name in _CLOSE_FLAGS[flag])
    income, tax = _ACCOUNTS[flag]
    pending = (
        "(SELECT COUNT(DISTINCT h.iID) FROM dbo.Ap_CloseBill AS h JOIN dbo.Ap_CloseBills AS b ON b.iID = h.iID"
        " WHERE h.cFlag = N'AR' AND ISNULL(h.cCheckMan, N'') = N'' AND iType < 2 AND ISNULL(cCancelNo, N'') = N'')"
    )
    rule = (
        f"ISNULL((SELECT TOP (1) LTRIM(RTRIM(a.cValue)) FROM dbo.AccInformation AS a WHERE a.cSysID = N'{flag}'"
        " AND a.cName = N'iHxRule' AND ISNUMERIC(a.cValue) = 1), N'0')"
    )
    parts = (
        f"CONVERT(varchar(12), ISNULL((SELECT SUM({closed}) FROM dbo.GL_mend AS m WHERE m.iyear = {year} AND m.iperiod = {month}), 0))",
        f"CONVERT(varchar(12), (SELECT COUNT(*) FROM dbo.code AS k WHERE k.iyear = {year} AND k.bend = 1"
        f" AND UPPER(LTRIM(RTRIM(ISNULL(k.cother, N'')))) = N'{flag}' AND {_money_account(cur, 'k')}))",
        _account_set(flag, year, income),
        _account_set(flag, year, tax),
        f"CONVERT(varchar(12), {pending})" if flag == "AR" else "N'0'",
        rule,
    )
    return _one("\n  + N'|' + ".join(parts))


def fund_sql(flag: str, year: str, cur: str = "") -> str:
    """收付款用的末级银行科目（不带其他辅助核算）|结算方式（同应收应付主数据的取法）。挑不到没有行。"""
    if re.fullmatch(r"[0-9]{4}", year or "") is None:
        raise ValueError("年度不合法")
    role = subjects.BANK
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + LTRIM(RTRIM(k.ccode)) + N'|' + ss.km AS v\nFROM dbo.code AS k\n"
        + _settle(_cb_where(flag, _side(flag)[4]))
        + f"WHERE k.iyear = {year} AND k.bend = 1 AND ISNULL(k.bclose, 0) = 0 AND {role.filter('k')} AND {_PLAIN}"
        f" AND {_money_account(cur, 'k')}\nORDER BY {role.order('k')};\n"
    )


def invoice_type_sql(customer: str) -> str:
    """客户能开的发票类型：有税号 26（专用发票），没有 27（普通发票）；U8 不给没有税号的客户开专用发票。"""
    expr = f"CASE WHEN {_filled('c.cCusRegCode')} THEN N'26' ELSE N'27' END"
    return _one(expr, f"FROM dbo.Customer AS c WHERE c.cCusCode = {literal(customer)}")


def has_arrival_sql() -> str:
    """账套用到货单（有已审核的蓝字普通采购到货单）为 1。"""
    inner = (
        "SELECT 1 FROM dbo.PU_ArrivalVouch AS h WHERE ISNULL(h.iBillType, 0) = 0 AND h.cBusType = N'普通采购' AND "
        + _filled("h.cverifier")
    )
    return _one(f"CASE WHEN EXISTS ({inner}) THEN N'1' ELSE N'0' END")


def buy_sell_pick_sql() -> str:
    """既能外购又能销售的简单存货（条件是采购、销售两侧挑单之和；不要求有结存，由本用例的采购入库供货）。

    仓库|供应商|采购部门|存货|采购类型|客户|销售类型|销售部门|业务员。
    """
    cols = ("w.cWhCode", "r.cVenCode", "r.cDepCode", "i.cInvCode", "pt.cPTCode",
            "t.cCusCode", "t.cSTCode", "t.cDepCode", "t.cPersonCode")
    row = " + N'|' + ".join(f"LTRIM(RTRIM({col}))" for col in cols)
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {row} AS v
FROM dbo.Warehouse AS w
JOIN dbo.Inventory AS i ON ISNULL(i.bPurchase, 0) = 1
{_pin_source()}
{_so_template()}
WHERE {_pin_inv()}
  AND {_sale_inv(0)}
ORDER BY w.cWhCode, i.cInvCode;
"""


def chain_samples() -> list[tuple[str, str]]:
    doc = DocNo("26", "0000000007")
    watches = [
        so_watch("100"), dispatch_watch("dl", "100"), out_watch("out", 100), sale_invoice_watch("inv", 100), stock_watch("W01", "I0001"),
        po_watch(100), arrival_watch("arr", 100), purchase_in_watch("rd", 100), purchase_invoice_watch("pi", 100),
        ledger_watch("AR", "C900001"), open_watch("inv_open", "AR", doc), close_watch("fund", 100),
    ]
    rows = [("chain-watch-" + item.name.replace("_", "-"), batch_sql([item])) for item in watches]
    rows += [("chain-watch-all", batch_sql(watches)), ("chain-watch-ledger-ap", batch_sql([ledger_watch("AP", "S900001")]))]
    rows += [("chain-doc-no-" + kind.replace("_", "-"), doc_no_sql(kind, 100)) for kind in _HEADS]
    for flag in ("AR", "AP"):
        tag = flag.lower()
        rows += [
            (f"chain-{tag}-control", control_sql(flag, doc)),
            (f"chain-{tag}-voucher", voucher_sql(flag, flag + "0000000000001", "C900001", (doc, DocNo("R0", "0000000008")))),
            (f"chain-{tag}-ready", ready_sql(flag, "2026-10-02")),
            (f"chain-{tag}-ready-fx", ready_sql(flag, "2026-10-02", "外币")),
            (f"chain-{tag}-fund", fund_sql(flag, "2026")),
            (f"chain-{tag}-fund-fx", fund_sql(flag, "2026", "外币")),
        ]
    return rows + [
        ("chain-invoice-type", invoice_type_sql("C900001")),
        ("chain-has-arrival", has_arrival_sql()),
        ("chain-buy-sell-pick", buy_sell_pick_sql()),
    ]
