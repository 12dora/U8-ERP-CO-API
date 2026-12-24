"""销售发票制单改写收入科目用例（arap_voucher_income）的挑单和回读 SQL。

只读；标识符是常量。发票 id 只接受正整数（safe_id），科目编码只接受 [0-9A-Za-z]（最长 40），外部业务号只接受 AR 加数字，
年度只接受 4 位数字，再拼进 SQL。每条 SQL 输出 ROW:<值>（发票行、凭证行每行一条）。
"""

from __future__ import annotations

import re

from co.e2e import subjects
from co.e2e.casespec.arap_voucher_merge_sql import safe_pz
from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import _SAFE, _avail, _sale_inv, _so_template, _template_cols

_ACCOUNT = re.compile(r"^[0-9A-Za-z]{1,40}\Z")
_YEAR = re.compile(r"^[0-9]{4}\Z")
# 每个仓库发 1 个，再留 1 的余量。
_STOCK_MIN = 2


def safe_account(raw: str) -> str:
    if _ACCOUNT.fullmatch(raw or "") is None:
        raise ValueError("科目编码不合法")
    return raw


def _one(expr: str, frm: str = "") -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v" + ("\n" + frm if frm else "") + ";\n"


def pick_sql() -> str:
    """同一个可销售简单存货在两个仓库里可用量都 >= 2（仓库 A 不管货位；B 可以管货位，只开发货单、不出库），
    客户等取最近一张已审核的销售订单。

    一行：客户|销售类型|部门|业务员|存货|仓库 A|仓库 B。
    """
    first = _avail("c.cWhCode = w.cWhCode AND c.cInvCode = i.cInvCode AND ISNULL(c.cBatch, N'') = N''")
    second = _avail("c.cWhCode = w2.cWhCode AND c.cInvCode = i.cInvCode AND ISNULL(c.cBatch, N'') = N''")
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {_template_cols()} + N'|' + LTRIM(RTRIM(w2.cWhCode)) AS v
FROM dbo.Warehouse AS w
JOIN dbo.Inventory AS i ON EXISTS (SELECT 1 FROM dbo.CurrentStock AS e WHERE e.cWhCode = w.cWhCode AND e.cInvCode = i.cInvCode)
JOIN dbo.Warehouse AS w2 ON w2.cWhCode <> w.cWhCode AND ISNULL(w2.bFreeze, 0) = 0
  AND LTRIM(RTRIM(w2.cWhCode)) {_SAFE}
{_so_template()}
WHERE ISNULL(w.bWhPos, 0) = 0
  AND {_sale_inv(0)}
  AND {first} >= {_STOCK_MIN}
  AND {second} >= {_STOCK_MIN}
ORDER BY w.cWhCode, i.cInvCode, w2.cWhCode;
"""


def inv_lines_sql(inv: str) -> str:
    """发票每一行（按 AutoID）：AutoID|仓库。"""
    expr = "CONVERT(varchar(20), b.AutoID) + N'|' + LTRIM(RTRIM(ISNULL(b.cWhCode, N'')))"
    return _one(expr, f"FROM dbo.SaleBillVouchs AS b WHERE b.SBVID = {safe_id(inv)} ORDER BY b.AutoID")


def audited_sql(inv: str) -> str:
    """发票的应收审核痕迹数：表头有应收审核人或审核日期 + 往来明细行数。0 表示没审核、没登记（预演后应仍为 0）。"""
    sid = safe_id(inv)
    expr = (
        "CONVERT(varchar(12),\n"
        f"  (SELECT COUNT(*) FROM dbo.SaleBillVouch AS h WHERE h.SBVID = {sid}"
        " AND (ISNULL(h.cVerifier, N'') <> N'' OR h.dArverifydate IS NOT NULL))\n"
        "  + (SELECT COUNT(*) FROM dbo.Ar_Detail AS d INNER JOIN dbo.SaleBillVouch AS h"
        f" ON d.cVouchType = h.cVouchType AND d.cVouchID = h.cSBVCode WHERE h.SBVID = {sid}))"
    )
    return _one(expr)


def account_sql(year: str, default: str, avoid: tuple[str, ...]) -> str:
    """改写用的收入科目：和默认收入科目 default 同科目类型、同余额方向的末级、未封存、不核算外币、不在 avoid 里的科目，
    先取同一级科目下的，再取常用收入一级下的；辅助核算只允许存货核算类项目（项目取发票行的存货，单据一定补得出），
    不带客户、供应商、部门、个人。没有时为空。"""
    if _YEAR.fullmatch(year or "") is None:
        raise ValueError("年度不合法")
    main = safe_account(default)
    skip = ", ".join("N'" + safe_account(code) + "'" for code in avoid) or "N''"
    same_top = (
        "EXISTS (SELECT 1 FROM dbo.code AS p WHERE p.iyear = c.iyear AND p.igrade = 1"
        f" AND N'{main}' LIKE LTRIM(RTRIM(p.ccode)) + N'%' AND c.ccode LIKE LTRIM(RTRIM(p.ccode)) + N'%')"
    )
    inner = (
        f"SELECT TOP (1) LTRIM(RTRIM(c.ccode)) FROM dbo.code AS c WHERE c.iyear = {year} AND c.bend = 1"
        " AND ISNULL(c.bclose, 0) = 0 AND ISNULL(c.cexch_name, N'') = N'' AND ISNULL(c.bcus, 0) = 0 AND ISNULL(c.bsup, 0) = 0"
        " AND ISNULL(c.bdept, 0) = 0 AND ISNULL(c.bperson, 0) = 0"
        " AND ISNULL(c.bcash, 0) = 0 AND ISNULL(c.bbank, 0) = 0 AND ISNULL(c.bCashItem, 0) = 0"
        " AND (ISNULL(c.bitem, 0) = 0 OR EXISTS (SELECT 1 FROM dbo.fitem AS f WHERE f.citem_class = c.cass_item"
        " AND LTRIM(RTRIM(ISNULL(f.ctable, N''))) = N'inventory'))"
        f" AND EXISTS (SELECT 1 FROM dbo.code AS d WHERE d.iyear = c.iyear AND d.ccode = N'{main}'"
        " AND d.cclass = c.cclass AND ISNULL(d.bproperty, 1) = ISNULL(c.bproperty, 1))"
        f" AND LTRIM(RTRIM(c.ccode)) NOT IN ({skip})"
        f" ORDER BY CASE WHEN {same_top} THEN 0 WHEN c.ccode LIKE N'{subjects.INCOME_USUAL}%' THEN 1 ELSE 2 END, c.ccode"
    )
    return _one(f"ISNULL(({inner}), N'')")


def pz_no_sql() -> str:
    """应收的外部业务号计数（Ap_CancelNo cType=PZ、cFlag=AR 的 iCancelNo，没有行为 0）：预演前后应不变。"""
    inner = "SELECT MAX(n.iCancelNo) FROM dbo.Ap_CancelNo AS n WHERE n.cType = N'PZ' AND n.cFlag = N'AR'"
    return _one(f"CONVERT(varchar(20), ISNULL(({inner}), 0))")


def measure_sql(year: str, account: str) -> str:
    """科目在该年度有计量单位（code.cmeasure 非空）输出 1，否则 0。"""
    if _YEAR.fullmatch(year or "") is None:
        raise ValueError("年度不合法")
    inner = (
        f"SELECT 1 FROM dbo.code AS m WHERE m.iyear = {year} AND m.ccode = N'{safe_account(account)}'"
        " AND ISNULL(m.cmeasure, N'') <> N''"
    )
    return _one(f"CASE WHEN EXISTS ({inner}) THEN N'1' ELSE N'0' END")


def voucher_qty_sql(pz: str) -> str:
    """凭证每一行（按 inid）：inid|科目有计量单位 1 / 0|借方数量|贷方数量（六位小数）。"""
    expr = (
        "CONVERT(varchar(6), g.inid) + N'|' + CASE WHEN ISNULL(c.cmeasure, N'') <> N'' THEN N'1' ELSE N'0' END"
        " + N'|' + CONVERT(varchar(40), CONVERT(decimal(28,6), ISNULL(g.nd_s, 0)))"
        " + N'|' + CONVERT(varchar(40), CONVERT(decimal(28,6), ISNULL(g.nc_s, 0)))"
    )
    frm = (
        "FROM dbo.GL_accvouch AS g LEFT JOIN dbo.code AS c ON c.iyear = g.iyear AND c.ccode = g.ccode\n"
        f"WHERE g.coutno_id = N'{safe_pz(pz)}' ORDER BY g.inid"
    )
    return _one(expr, frm)


def left_sql(pz: str) -> str:
    """取消制单之后还引用该外部业务号的行数（凭证行、往来明细）。0 表示清干净了。"""
    safe = safe_pz(pz)
    expr = (
        "CONVERT(varchar(12),\n"
        f"  (SELECT COUNT(*) FROM dbo.GL_accvouch AS g WHERE g.coutno_id = N'{safe}')\n"
        f"  + (SELECT COUNT(*) FROM dbo.Ar_Detail AS d WHERE d.cPZid = N'{safe}'))"
    )
    return _one(expr)


def voucher_income_samples() -> list[tuple[str, str]]:
    return [
        ("avi-pick", pick_sql()),
        ("avi-inv-lines", inv_lines_sql("100")),
        ("avi-audited", audited_sql("100")),
        ("avi-account", account_sql("2026", "6001", ("600101", "600102"))),
        ("avi-pz-no", pz_no_sql()),
        ("avi-left", left_sql("AR0000000000001")),
        ("avi-measure", measure_sql("2026", "600101")),
        ("avi-voucher-qty", voucher_qty_sql("AR0000000000001")),
    ]
