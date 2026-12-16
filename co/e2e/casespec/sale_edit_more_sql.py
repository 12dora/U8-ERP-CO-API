"""销售链生单、修改与变更扩展用例（sale_edit_more）的挑单、状态模拟与回读 SQL。

标识符常量，id 只收正整数（safe_id），编码只收 safe_lot。一行 ROW:a|b|…。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import safe_lot


def _row(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _num(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,2), ISNULL({expr}, 0)))"


def _safe_col(col: str, prefix: str) -> str:
    c = safe_lot(col).lower()
    if not c.startswith(prefix) or not c[len(prefix) :].isdigit():
        raise ValueError("非法的自定义项列名")
    return c


def acc_opt_sql(sys_id: str, name: str) -> str:
    """读账套选项 AccInformation（优先 cValue，空时回落 cDefault）。"""
    s, n = safe_lot(sys_id), safe_lot(name)
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + LOWER(LTRIM(RTRIM("
        "ISNULL(NULLIF(LTRIM(RTRIM(cValue)), N''), ISNULL(cDefault, N''))))) AS v\n"
        f"FROM dbo.AccInformation WHERE cSysID = N'{s}' AND cName = N'{n}';\n"
    )


def disp_price_sql(dl: str) -> str:
    """发货单第 1 行：含税单价|价税合计|无税+税额差<=0.02|已审核|有变更人|部门|业务员|协议。"""
    bal = "CASE WHEN ABS(ISNULL(d.iMoney,0) + ISNULL(d.iTax,0) - ISNULL(d.iSum,0)) <= 0.02 THEN N'1' ELSE N'0' END"
    ver = "CASE WHEN ISNULL(LTRIM(RTRIM(h.cVerifier)), N'') = N'' THEN N'0' ELSE N'1' END"
    chg = "CASE WHEN ISNULL(LTRIM(RTRIM(h.cChanger)), N'') = N'' THEN N'0' ELSE N'1' END"
    expr = (
        _num("d.iTaxUnitPrice") + " + N'|' + " + _num("d.iSum") + " + N'|' + " + bal
        + " + N'|' + " + ver + " + N'|' + " + chg
        + " + N'|' + ISNULL(LTRIM(RTRIM(h.cDepCode)), N'')"
        + " + N'|' + ISNULL(LTRIM(RTRIM(h.cPersonCode)), N'')"
        + " + N'|' + ISNULL(LTRIM(RTRIM(h.cGatheringPlan)), N'')"
    )
    frm = f"FROM dbo.DispatchList AS h JOIN dbo.DispatchLists AS d ON d.DLID = h.DLID WHERE h.DLID = {safe_id(dl)} ORDER BY d.iDLsID"
    return "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def disp_rate_sum_sql(dl: str) -> str:
    """发货单表头税率|第 1 行价税合计。"""
    expr = _num("h.iTaxRate") + " + N'|' + " + _num("d.iSum")
    frm = f"FROM dbo.DispatchList AS h JOIN dbo.DispatchLists AS d ON d.DLID = h.DLID WHERE h.DLID = {safe_id(dl)} ORDER BY d.iDLsID"
    return "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def set_dl_line_closer_sql(dlsid: str) -> str:
    """将自建发货单行标记为已关闭（cSCloser），用于验证已关闭行拒绝变更表头税率。"""
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.DispatchLists SET cSCloser = N'E2E-CLOSE' WHERE iDLsID = {safe_id(dlsid)} "
        "AND LTRIM(RTRIM(ISNULL(cSCloser, N''))) = N'';\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def clear_dl_line_closer_sql(dlsid: str) -> str:
    """恢复自建发货单行的关闭人为空。"""
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.DispatchLists SET cSCloser = NULL WHERE iDLsID = {safe_id(dlsid)} "
        "AND LTRIM(RTRIM(ISNULL(cSCloser, N''))) <> N'';\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def so_lines_sql(so: str) -> str:
    """销售订单的全部行 iSOsID（按主键升序）。"""
    return _row("CONVERT(varchar(20), d.iSOsID)", f"FROM dbo.SO_SODetails AS d WHERE d.ID = {safe_id(so)} ORDER BY d.iSOsID")


def so_fh_money_sql(so: str) -> str:
    """订单累计发货数量|累计发货金额。"""
    expr = _num("SUM(d.iFHQuantity)") + " + N'|' + " + _num("SUM(d.iFHMoney)")
    return _row(expr, f"FROM dbo.SO_SODetails AS d WHERE d.ID = {safe_id(so)}")


def so_kp_money_sql(so: str) -> str:
    """订单累计开票数量|累计开票金额。"""
    expr = _num("SUM(d.iKPQuantity)") + " + N'|' + " + _num("SUM(d.iKPMoney)")
    return _row(expr, f"FROM dbo.SO_SODetails AS d WHERE d.ID = {safe_id(so)}")


def dl_lines_sql(dl: str) -> str:
    """发货单 / 退货单每行：iDLsID|iQuantity|iTaxUnitPrice|iSum。"""
    expr = "CONVERT(varchar(20), d.iDLsID) + N'|' + " + _num("d.iQuantity") + " + N'|' + " + _num("d.iTaxUnitPrice") + " + N'|' + " + _num("d.iSum")
    return _row(expr, f"FROM dbo.DispatchLists AS d WHERE d.DLID = {safe_id(dl)} ORDER BY d.iDLsID")


def dl_credit_sql(dl: str) -> str:
    """发货单 / 退货单表头：bCredit|cGatheringPlan。"""
    expr = "CONVERT(varchar(5), ISNULL(h.bCredit, 0)) + N'|' + ISNULL(LTRIM(RTRIM(h.cGatheringPlan)), N'')"
    return _row(expr, f"FROM dbo.DispatchList AS h WHERE h.DLID = {safe_id(dl)}")


def inv_lines_sql(sbv: str) -> str:
    """销售发票每行：AutoID|iQuantity|iTaxUnitPrice|iSum。"""
    expr = "CONVERT(varchar(20), d.AutoID) + N'|' + " + _num("d.iQuantity") + " + N'|' + " + _num("d.iTaxUnitPrice") + " + N'|' + " + _num("d.iSum")
    return _row(expr, f"FROM dbo.SaleBillVouchs AS d WHERE d.SBVID = {safe_id(sbv)} ORDER BY d.AutoID")


def inv_out_links_sql(sbv: str) -> str:
    """销售发票每行出库关联：AutoID|isaleoutid|cbsaleout。"""
    expr = (
        "CONVERT(varchar(20), d.AutoID) + N'|' + CONVERT(varchar(20), ISNULL(d.isaleoutid, 0))"
        " + N'|' + ISNULL(LTRIM(RTRIM(d.cbsaleout)), N'')"
    )
    return _row(expr, f"FROM dbo.SaleBillVouchs AS d WHERE d.SBVID = {safe_id(sbv)} ORDER BY d.AutoID")


def dl_acc_sql(dlsid: str) -> str:
    """发货单 / 退货单行累计：iRetQuantity|fretqtywkp|iSettleQuantity。"""
    expr = _num("d.iRetQuantity") + " + N'|' + " + _num("d.fretqtywkp") + " + N'|' + " + _num("d.iSettleQuantity")
    return _row(expr, f"FROM dbo.DispatchLists AS d WHERE d.iDLsID = {safe_id(dlsid)}")


def out_head_sql(out_id: str) -> str:
    """销售出库单表头：cWhCode|cMemo|cDefine1|dDate。"""
    expr = (
        "ISNULL(LTRIM(RTRIM(h.cWhCode)), N'')"
        " + N'|' + ISNULL(CONVERT(nvarchar(120), h.cMemo), N'')"
        " + N'|' + ISNULL(CONVERT(nvarchar(120), h.cDefine1), N'')"
        " + N'|' + ISNULL(CONVERT(varchar(10), h.dDate, 23), N'')"
    )
    return _row(expr, f"FROM dbo.rdrecord32 AS h WHERE h.ID = {safe_id(out_id)}")


def pick_out_head_cdef_sql() -> str:
    """查 rdrecord32 表头 cDefine1–16 的列名与数据类型（列名|类型）。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + LOWER(COLUMN_NAME) + N'|' + LOWER(DATA_TYPE) AS v\n"
        "FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = N'dbo' AND TABLE_NAME = N'rdrecord32' "
        "AND LOWER(COLUMN_NAME) LIKE N'cdefine%' ORDER BY ORDINAL_POSITION;\n"
    )


def out_head_cdef_val_sql(out_id: str, col: str, is_date: bool = False) -> str:
    """读回销售出库单表头 cDefineN 列的值（日期列按 yyyy-MM-dd）。"""
    c = _safe_col(col, "cdefine")
    expr = f"ISNULL(CONVERT(varchar(10), h.{c}, 23), N'')" if is_date else f"ISNULL(CONVERT(nvarchar(120), h.{c}), N'')"
    return _row(expr, f"FROM dbo.rdrecord32 AS h WHERE h.ID = {safe_id(out_id)}")


def out_lines_sql(out_id: str) -> str:
    """销售出库单表体行：AutoID|iDLsID|iQuantity|fSettleQty。"""
    expr = (
        "CONVERT(varchar(20), d.AutoID) + N'|' + CONVERT(varchar(20), ISNULL(d.iDLsID, 0))"
        " + N'|' + " + _num("d.iQuantity") + " + N'|' + " + _num("d.fSettleQty")
    )
    return _row(expr, f"FROM dbo.rdrecords32 AS d WHERE d.ID = {safe_id(out_id)} ORDER BY d.AutoID")


def out_count_for_dl_sql(dl: str) -> str:
    """指向发货单 dl 的销售出库行数。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), COUNT(*)) AS v\n"
        f"FROM dbo.rdrecords32 AS r JOIN dbo.DispatchLists AS d ON d.iDLsID = r.iDLsID WHERE d.DLID = {safe_id(dl)};\n"
    )


def stock_fout_sql(wh: str, inv: str) -> str:
    """现存量待出库合计 CurrentStock.fOutQuantity。"""
    w, i = safe_lot(wh), safe_lot(inv)
    return _row(_num("SUM(ISNULL(c.fOutQuantity, 0))"), f"FROM dbo.CurrentStock AS c WHERE c.cWhCode = N'{w}' AND c.cInvCode = N'{i}'")


def alt_wh_sql(exclude_wh: str) -> str:
    """挑一个与 exclude_wh 不同的未冻结、未停用、非货位管理仓库编码。"""
    wh = safe_lot(exclude_wh)
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + LTRIM(RTRIM(w.cWhCode)) AS v\n"
        f"FROM dbo.Warehouse AS w WHERE ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bFreeze, 0) = 0 AND w.dWhEndDate IS NULL "
        f"AND LTRIM(RTRIM(w.cWhCode)) <> N'{wh}' "
        "AND w.cWhCode NOT LIKE N'%[^0-9A-Za-z._-]%' ORDER BY w.cWhCode;\n"
    )


def alt_dep_per_sql(exclude_dep: str) -> str:
    """挑一个与 exclude_dep 不同的末级部门和该部门下的在职人员。"""
    dep = safe_lot(exclude_dep)
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + LTRIM(RTRIM(d.cDepCode)) + N'|' + LTRIM(RTRIM(p.cPersonCode)) AS v\n"
        "FROM dbo.Department AS d JOIN dbo.Person AS p ON p.cDepCode = d.cDepCode "
        f"WHERE ISNULL(d.bDepEnd, 0) = 1 AND d.dDepEndDate IS NULL AND LTRIM(RTRIM(d.cDepCode)) <> N'{dep}' "
        "AND (p.dPInValidDate IS NULL OR p.dPInValidDate >= GETDATE()) "
        "AND d.cDepCode NOT LIKE N'%[^0-9A-Za-z._-]%' AND p.cPersonCode NOT LIKE N'%[^0-9A-Za-z._-]%' "
        "ORDER BY d.cDepCode, p.cPersonCode;\n"
    )


def pick_plan_sql() -> str:
    """挑一条收付款协议编码（用于验证立账与已开票发货单拒绝改协议）。"""
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + LTRIM(RTRIM(cCode)) AS v\n"
        "FROM dbo.AA_Agreement WHERE cCode NOT LIKE N'%[^0-9A-Za-z._-]%' ORDER BY cCode;\n"
    )


def pick_hdefine_sql() -> str:
    """发货单表头扩展表里的文本列（如 chdefine1）。"""
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + LOWER(COLUMN_NAME) AS v\n"
        "FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = N'DispatchList_extradefine' "
        "AND DATA_TYPE IN (N'nvarchar', N'varchar') AND COLUMN_NAME LIKE N'chdefine%' ORDER BY ORDINAL_POSITION;\n"
    )


def hdefine_val_sql(dl: str, col: str) -> str:
    """读回发货单扩展自定义项列的值（列名限于 chdefine1–99）。"""
    c = _safe_col(col, "chdefine")
    return _row(f"ISNULL(CONVERT(nvarchar(120), e.{c}), N'')", f"FROM dbo.DispatchList_extradefine AS e WHERE e.DLID = {safe_id(dl)}")


def pick_out_cbdef_sql() -> str:
    """挑一个 rdrecords32_extradefine 里的文本 cbdefineN 列。"""
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + LOWER(COLUMN_NAME) AS v\n"
        "FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = N'rdrecords32_extradefine' "
        "AND DATA_TYPE IN (N'nvarchar', N'varchar') AND COLUMN_NAME LIKE N'cbdefine%' ORDER BY ORDINAL_POSITION;\n"
    )


def pick_common_cbdef_sql() -> str:
    """挑 DispatchLists_extradefine 与 rdrecords32_extradefine 共有的 cbdefineN 列（列名|类型）。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + LOWER(a.COLUMN_NAME) + N'|' + LOWER(b.DATA_TYPE) AS v\n"
        "FROM INFORMATION_SCHEMA.COLUMNS AS a JOIN INFORMATION_SCHEMA.COLUMNS AS b "
        "ON LOWER(a.COLUMN_NAME) = LOWER(b.COLUMN_NAME) "
        "WHERE a.TABLE_NAME = N'DispatchLists_extradefine' AND b.TABLE_NAME = N'rdrecords32_extradefine' "
        "AND LOWER(a.COLUMN_NAME) LIKE N'cbdefine%' ORDER BY b.ORDINAL_POSITION;\n"
    )


def out_cbdef_val_sql(autoid: str, col: str) -> str:
    """读回销售出库行扩展自定义项列的值（列名限于 cbdefine1–99）。"""
    c = _safe_col(col, "cbdefine")
    return _row(f"ISNULL(CONVERT(nvarchar(120), e.{c}), N'')", f"FROM dbo.rdrecords32_extradefine AS e WHERE e.AutoID = {safe_id(autoid)}")


def sale_edit_more_samples() -> list[tuple[str, str]]:
    return [
        ("sale-edit-more-acc-opt", acc_opt_sql("SA", "bOverOrder")),
        ("sale-edit-more-disp-price", disp_price_sql("100")),
        ("sale-edit-more-disp-rate-sum", disp_rate_sum_sql("100")),
        ("sale-edit-more-set-closer", set_dl_line_closer_sql("100")),
        ("sale-edit-more-clear-closer", clear_dl_line_closer_sql("100")),
        ("sale-edit-more-so-lines", so_lines_sql("100")),
        ("sale-edit-more-so-fh-money", so_fh_money_sql("100")),
        ("sale-edit-more-so-kp-money", so_kp_money_sql("100")),
        ("sale-edit-more-dl-lines", dl_lines_sql("100")),
        ("sale-edit-more-dl-credit", dl_credit_sql("100")),
        ("sale-edit-more-inv-lines", inv_lines_sql("100")),
        ("sale-edit-more-inv-links", inv_out_links_sql("100")),
        ("sale-edit-more-dl-acc", dl_acc_sql("100")),
        ("sale-edit-more-out-head", out_head_sql("100")),
        ("sale-edit-more-out-head-cdef", pick_out_head_cdef_sql()),
        ("sale-edit-more-out-head-cdef-val", out_head_cdef_val_sql("100", "cdefine6", True)),
        ("sale-edit-more-out-lines", out_lines_sql("100")),
        ("sale-edit-more-out-count", out_count_for_dl_sql("100")),
        ("sale-edit-more-stock-fout", stock_fout_sql("W01", "I0001")),
        ("sale-edit-more-alt-wh", alt_wh_sql("W01")),
        ("sale-edit-more-alt-dep", alt_dep_per_sql("D901")),
        ("sale-edit-more-pick-plan", pick_plan_sql()),
        ("sale-edit-more-pick-hdef", pick_hdefine_sql()),
        ("sale-edit-more-hdef-val", hdefine_val_sql("100", "chdefine1")),
        ("sale-edit-more-pick-out-cbdef", pick_out_cbdef_sql()),
        ("sale-edit-more-pick-common-cbdef", pick_common_cbdef_sql()),
        ("sale-edit-more-out-cbdef-val", out_cbdef_val_sql("100", "cbdefine5")),
    ]
