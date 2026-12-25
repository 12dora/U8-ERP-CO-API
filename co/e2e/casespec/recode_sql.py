"""月底改码与已审核订单变更（recode）的挑单与回读 SQL。

只读；表名、列名是常量，编码只接受 [0-9A-Za-z._-]（safe_lot），id 只接受正整数（safe_id），再拼进 SQL。
挑单返回一行 ROW:a|b|…，挑不到返回空；多行回读按主键排序。扩展自定义项 cbdefine5 先按目录查列类型，
账套没有这一列时用例跳过该项（列不存在时不能直接引用）。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import _SAFE, _avail, _blank, _so_template, _template_cols, safe_lot

# 用例最多出库 3 个，留 1 个余量。
_STOCK_MIN = 4
EXT_COL = "cbdefine5"
# 扩展表 → 表体主键列。
_EXT = {"SO_SODetails_extradefine": "iSOsID", "DispatchLists_extradefine": "iDLsID"}


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _qty(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL({expr}, 0)))"


def _txt(expr: str) -> str:
    return f"ISNULL(LTRIM(RTRIM(CONVERT(nvarchar(200), {expr}))), N'')"


def _flag(col: str) -> str:
    return f"CASE WHEN {_blank(col)} THEN N'0' ELSE N'1' END"


def _plain_inv(alias: str) -> str:
    """可销售、无批次、非质检、非序列号、非服务、单计量、无自由项的存货（同 stock_plus_sql._sale_inv）。"""
    free = " AND ".join(f"ISNULL({alias}.bFree{i}, 0) = 0" for i in range(1, 11))
    return (
        f"ISNULL({alias}.bSale, 0) = 1 AND ISNULL({alias}.bInvBatch, 0) = 0 AND ISNULL({alias}.bInvQuality, 0) = 0"
        f" AND ISNULL({alias}.bSerial, 0) = 0 AND ISNULL({alias}.bService, 0) = 0 AND ISNULL({alias}.iGroupType, 0) = 0"
        f" AND {free} AND LTRIM(RTRIM({alias}.cInvCode)) {_SAFE} AND LEN({alias}.cInvCode) <= 60"
    )


def pair_sql() -> str:
    """不管货位的仓库里可用量 >= 4 的两种可销售简单存货 A、B（主计量单位相同），客户等取最近一张已审核的销售订单。

    一行：客户|销售类型|部门|业务员|存货 A|仓库|存货 B。
    """
    stock_a = _avail("c.cWhCode = w.cWhCode AND c.cInvCode = i.cInvCode AND ISNULL(c.cBatch, N'') = N''")
    stock_b = _avail("c.cWhCode = w.cWhCode AND c.cInvCode = j.cInvCode AND ISNULL(c.cBatch, N'') = N''")
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {_template_cols()} + N'|' + LTRIM(RTRIM(b.cInvCode)) AS v
FROM dbo.Warehouse AS w
JOIN dbo.Inventory AS i ON EXISTS (SELECT 1 FROM dbo.CurrentStock AS e WHERE e.cWhCode = w.cWhCode AND e.cInvCode = i.cInvCode)
{_so_template()}
CROSS APPLY (
  SELECT TOP (1) j.cInvCode FROM dbo.Inventory AS j
  WHERE j.cInvCode <> i.cInvCode AND j.cComUnitCode = i.cComUnitCode AND {_plain_inv("j")}
    AND {stock_b} >= {_STOCK_MIN}
  ORDER BY j.cInvCode
) AS b
WHERE ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bFreeze, 0) = 0 AND LTRIM(RTRIM(w.cWhCode)) {_SAFE}
  AND {_plain_inv("i")}
  AND {stock_a} >= {_STOCK_MIN}
ORDER BY w.cWhCode, i.cInvCode;
"""


def person_sql(person: str, dep: str) -> str:
    """另一个有效业务员及其末级、未停用部门（优先部门也不同）。一行：业务员|部门。"""
    cur, cur_dep = safe_lot(person), safe_lot(dep)
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(p.cPersonCode)) + N'|' + LTRIM(RTRIM(d.cDepCode)) AS v
FROM dbo.Person AS p
JOIN dbo.Department AS d ON d.cDepCode = p.cDepCode AND d.bDepEnd = 1 AND d.dDepEndDate IS NULL
WHERE LTRIM(RTRIM(p.cPersonCode)) <> N'{cur}' AND LTRIM(RTRIM(p.cPersonCode)) {_SAFE}
  AND LTRIM(RTRIM(d.cDepCode)) {_SAFE} AND LEN(p.cPersonCode) <= 20
  AND (p.dPInValidDate IS NULL OR p.dPInValidDate >= CONVERT(date, GETDATE()))
ORDER BY CASE WHEN LTRIM(RTRIM(d.cDepCode)) <> N'{cur_dep}' THEN 0 ELSE 1 END, p.cPersonCode;
"""


def other_wh_sql(wh: str, inv: str) -> str:
    """该存货有可用量（>= 3）的另一个不管货位、未冻结的仓库。一行：仓库。"""
    stock = _avail("c.cWhCode = w.cWhCode AND c.cInvCode = N'" + safe_lot(inv) + "' AND ISNULL(c.cBatch, N'') = N''")
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(w.cWhCode)) AS v
FROM dbo.Warehouse AS w
WHERE LTRIM(RTRIM(w.cWhCode)) <> N'{safe_lot(wh)}' AND ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bFreeze, 0) = 0
  AND LTRIM(RTRIM(w.cWhCode)) {_SAFE} AND {stock} >= 3
ORDER BY w.cWhCode;
"""


def stock_sql(wh: str, inv: str) -> str:
    """现存量 CurrentStock.iQuantity（该仓库、存货、无批号）的合计。"""
    where = f"c.cWhCode = N'{safe_lot(wh)}' AND c.cInvCode = N'{safe_lot(inv)}' AND ISNULL(c.cBatch, N'') = N''"
    return _one(_qty("SUM(c.iQuantity)"), "FROM dbo.CurrentStock AS c WHERE " + where)


SO_LINE_COLS = 6


def stale_names_sql(kind: str, doc: str) -> str:
    """单据行里名称没跟存货走的行数：返回「行数」或「行数：存的名称/项目编码/项目名称」（取一行）。存货名称应是档案上的；项目大类取存货档案的（fitem.ctable = inventory），项目编码、名称也应是行上存货的。"""
    table, key = {"sale_order": ("SO_SODetails", "ID"), "dispatch": ("DispatchLists", "DLID")}[kind]
    frm = (
        f"FROM dbo.{table} AS d JOIN dbo.Inventory AS i ON i.cInvCode = d.cInvCode"
        " LEFT JOIN dbo.fitem AS f ON f.citem_class = d.cItem_class AND f.ctable = N'inventory'"
        f" WHERE d.{key} = {safe_id(doc)} AND (ISNULL(d.cInvName, N'') <> i.cInvName OR (f.citem_class IS NOT NULL"
        " AND (ISNULL(d.cItemCode, N'') <> d.cInvCode OR ISNULL(d.cItemName, N'') <> i.cInvName)))"
    )
    shown = "ISNULL(MIN(ISNULL(d.cInvName, N'') + N'/' + ISNULL(d.cItemCode, N'') + N'/' + ISNULL(d.cItemName, N'')), N'')"
    return _one(f"CONVERT(varchar(10), COUNT(*)) + CASE WHEN COUNT(*) = 0 THEN N'' ELSE N'：' + {shown} END", frm)


def project_lines_sql(so: str) -> str:
    """订单带项目的行数。"""
    return _one("CONVERT(varchar(10), COUNT(*))", f"FROM dbo.SO_SODetails WHERE ID = {safe_id(so)} AND ISNULL(cItemCode, N'') <> N''")


def so_lines_sql(so: str) -> str:
    """订单每一行：iSOsID|存货|数量|含税单价|累计发货 iFHQuantity|累计出库 foutquantity（按 iSOsID）。"""
    expr = (
        "CONVERT(varchar(20), d.iSOsID) + N'|' + LTRIM(RTRIM(d.cInvCode)) + N'|' + " + _qty("d.iQuantity")
        + " + N'|' + " + _qty("d.iTaxUnitPrice") + " + N'|' + " + _qty("d.iFHQuantity") + " + N'|' + " + _qty("d.foutquantity")
    )
    return _one(expr, f"FROM dbo.SO_SODetails AS d WHERE d.ID = {safe_id(so)} ORDER BY d.iSOsID")


def so_head_sql(so: str) -> str:
    """订单表头：已审核|有变更人|业务员|部门。"""
    expr = (
        f"{_flag('h.cVerifier')} + N'|' + {_flag('h.cChanger')} + N'|' + {_txt('h.cPersonCode')}"
        f" + N'|' + {_txt('h.cDepCode')}"
    )
    return _one(expr, f"FROM dbo.SO_SOMain AS h WHERE h.ID = {safe_id(so)}")


DL_HEAD_COLS = 5


def dl_head_sql(dl: str) -> str:
    """发货单表头：单据日期（yyyy-mm-dd）|发货地址|备注|已审核|变更原因。"""
    expr = (
        "ISNULL(CONVERT(varchar(10), h.dDate, 23), N'') + N'|' + " + _txt("h.cShipAddress") + " + N'|' + "
        + _txt("h.cMemo") + f" + N'|' + {_flag('h.cVerifier')} + N'|' + " + _txt("h.cChangeMemo")
    )
    return _one(expr, f"FROM dbo.DispatchList AS h WHERE h.DLID = {safe_id(dl)}")


DL_LINE_COLS = 6


def dl_lines_sql(dl: str) -> str:
    """发货单每一行：iDLsID|存货|数量|含税单价|仓库|累计出库 fOutQuantity（按 iDLsID）。"""
    expr = (
        "CONVERT(varchar(20), x.iDLsID) + N'|' + LTRIM(RTRIM(x.cInvCode)) + N'|' + " + _qty("x.iQuantity")
        + " + N'|' + " + _qty("x.iTaxUnitPrice") + " + N'|' + " + _txt("x.cWhCode") + " + N'|' + " + _qty("x.fOutQuantity")
    )
    return _one(expr, f"FROM dbo.DispatchLists AS x WHERE x.DLID = {safe_id(dl)} ORDER BY x.iDLsID")


def out_lines_sql(out: str) -> str:
    """销售出库单每一行：存货|数量|表头已审核（cHandler 有值为 1）（按 AutoID）。"""
    expr = "LTRIM(RTRIM(b.cInvCode)) + N'|' + " + _qty("b.iQuantity") + f" + N'|' + {_flag('h.cHandler')}"
    frm = f"FROM dbo.rdrecords32 AS b JOIN dbo.rdrecord32 AS h ON h.ID = b.ID WHERE b.ID = {safe_id(out)} ORDER BY b.AutoID"
    return _one(expr, frm)


_HEADS = {"dispatch": ("DispatchList", "DLID"), "sale_out": ("rdrecord32", "ID"), "sale_order": ("SO_SOMain", "ID")}


def exists_sql(kind: str, doc: str) -> str:
    """表头还在的行数（0 即已删除）。"""
    table, key = _HEADS[kind]
    return _one("CONVERT(varchar(10), COUNT(*))", f"FROM dbo.{table} AS h WHERE h.{key} = {safe_id(doc)}")


def ext_col_sql(table: str) -> str:
    """扩展表里 cbdefine5 的类型|字符长度（-1 不限，非文本 0）；表或列不存在时没有行。"""
    if table not in _EXT:
        raise ValueError("扩展表不合法")
    chars = (
        "CASE WHEN c.max_length < 0 THEN -1 WHEN TYPE_NAME(c.system_type_id) IN (N'nchar', N'nvarchar') THEN c.max_length / 2"
        " WHEN TYPE_NAME(c.system_type_id) IN (N'char', N'varchar') THEN c.max_length ELSE 0 END"
    )
    return (
        f"SET NOCOUNT ON;\nSELECT N'ROW:' + TYPE_NAME(c.system_type_id) + N'|' + CONVERT(varchar(20), {chars}) AS v\n"
        f"FROM sys.columns AS c WHERE c.object_id = OBJECT_ID(N'dbo.{table}', N'U') AND LOWER(c.name) = N'{EXT_COL}';\n"
    )


def ext_val_sql(table: str, line: str, date_col: bool) -> str:
    """扩展表某行的 cbdefine5 值，日期列按 yyyy-mm-dd；没有扩展行时没有行。"""
    if table not in _EXT:
        raise ValueError("扩展表不合法")
    col = f"CONVERT(varchar(10), e.{EXT_COL}, 23)" if date_col else f"CONVERT(nvarchar(200), e.{EXT_COL})"
    return _one(f"ISNULL(LTRIM(RTRIM({col})), N'')", f"FROM dbo.{table} AS e WHERE e.{_EXT[table]} = {safe_id(line)}")


def recode_samples() -> list[tuple[str, str]]:
    return [
        ("rc-pair", pair_sql()),
        ("rc-person", person_sql("P1", "D1")),
        ("rc-wh", other_wh_sql("W1", "I1")),
        ("rc-stock", stock_sql("W1", "I1")),
        ("rc-so-lines", so_lines_sql("100")),
        ("rc-so-head", so_head_sql("100")),
        ("rc-dl-head", dl_head_sql("100")),
        ("rc-dl-lines", dl_lines_sql("100")),
        ("rc-out-lines", out_lines_sql("100")),
        ("rc-exists-dl", exists_sql("dispatch", "100")),
        ("rc-exists-out", exists_sql("sale_out", "100")),
        ("rc-ext-so", ext_col_sql("SO_SODetails_extradefine")),
        ("rc-ext-dl-val", ext_val_sql("DispatchLists_extradefine", "100", False)),
        ("rc-ext-so-date", ext_val_sql("SO_SODetails_extradefine", "100", True)),
    ]
