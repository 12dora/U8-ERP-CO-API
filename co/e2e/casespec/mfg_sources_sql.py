"""材料出库、产成品入库的多来源、红字、超量与替代料用例（mfg_sources）的挑单与回读 SQL。

只读；编码只接受 [0-9A-Za-z._-]，id 只接受正整数（safe_id），再拼进 SQL。挑单返回一行 ROW:a|b|…，挑不到返回空。
"""

from __future__ import annotations

from collections.abc import Sequence

from co.e2e.casespec.stock_misc_sql import safe_id

_SAFE = "NOT LIKE N'%[^0-9A-Za-z._-]%'"
_PLAIN = (
    "ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0"
    " AND ISNULL(i.iGroupType, 0) = 0 AND "
    + " AND ".join(f"ISNULL(i.bFree{n}, 0) = 0" for n in range(1, 11))
)
_WH = "ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bFreeze, 0) = 0 AND LTRIM(RTRIM(w.cWhCode)) " + _SAFE


def _text(expr: str) -> str:
    return f"LTRIM(RTRIM(CONVERT(nvarchar(60), {expr})))"


def _qty(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(28, 4), ISNULL({expr}, 0)))"


def _row(cells: Sequence[str]) -> str:
    return "SELECT TOP (1) N'ROW:' + " + " + N'|' + ".join(cells) + " AS v\n"



def _allocs() -> str:
    # 已审核、不走审批流的订单的领用子件（先挑剩余 >= 3 的），加一个现存量 >= 4 的不管货位仓库。
    return f"""SET NOCOUNT ON;
WITH c AS (
  SELECT TOP (400) d.MoId, d.MoDId, a.AllocateId, a.InvCode, m.MoCode, s.cWhCode AS wh, d.MDeptCode AS dep,
    CASE WHEN ISNULL(a.Qty, 0) - ISNULL(a.IssQty, 0) >= 3 THEN 0 ELSE 1 END AS used
  FROM dbo.mom_orderdetail AS d
  JOIN dbo.mom_order AS m ON m.MoId = d.MoId
  JOIN dbo.mom_moallocate AS a ON a.MoDId = d.MoDId
  JOIN dbo.Inventory AS i ON i.cInvCode = a.InvCode
  JOIN (SELECT cInvCode, cWhCode FROM dbo.CurrentStock GROUP BY cInvCode, cWhCode HAVING SUM(ISNULL(iQuantity, 0)) >= 4)
    AS s ON s.cInvCode = a.InvCode
  JOIN dbo.Warehouse AS w ON w.cWhCode = s.cWhCode
  WHERE d.Status = 3 AND ISNULL(d.IsWFControlled, 0) = 0 AND a.WIPType = 3 AND a.ProductType = 1
    AND ISNULL(a.ByproductFlag, 0) = 0 AND ISNULL(a.Qty, 0) > 0 AND {_PLAIN} AND {_WH} AND LTRIM(RTRIM(m.MoCode)) {_SAFE}
  ORDER BY used, d.MoId DESC, a.AllocateId, s.cWhCode
)
"""


def two_orders_sql() -> str:
    # 两张订单各一个子件，同一个仓库：MoId|AllocateId|MoId|AllocateId|仓库。
    cells = (_text("x.MoId"), _text("x.AllocateId"), _text("y.MoId"), _text("y.AllocateId"), _text("x.wh"))
    return (
        _allocs() + _row(cells) + "FROM c AS x JOIN c AS y ON y.wh = x.wh AND y.MoId < x.MoId\n"
        "ORDER BY x.used, y.used, x.MoId DESC, y.MoId DESC, x.AllocateId, y.AllocateId;\n"
    )


def one_alloc_sql() -> str:
    """一个子件：MoId|AllocateId|仓库|存货|订单部门。"""
    cells = (_text("c.MoId"), _text("c.AllocateId"), _text("c.wh"), _text("c.InvCode"), _text("c.dep"))
    return (
        _allocs() + _row(cells) + f"FROM c WHERE LTRIM(RTRIM(c.InvCode)) {_SAFE} AND LTRIM(RTRIM(ISNULL(c.dep, N''))) {_SAFE}\n"
        "AND ISNULL(c.dep, N'') <> N'' ORDER BY c.used, c.MoId DESC, c.AllocateId;\n"
    )


def substitute_sql() -> str:
    # 未领料、没有替代料的领用子件，加一个有现存量 >= 4、允许做 BOM 子件、不是该订单行母件和子件的存货：
    # MoId|MoDId|AllocateId|子件行号|子件存货|替代存货|仓库。
    cells = (_text("d.MoId"), _text("d.MoDId"), _text("a.AllocateId"), _text("a.SortSeq"), _text("a.InvCode"),
             _text("i.cInvCode"), _text("w.cWhCode"))
    return f"""SET NOCOUNT ON;
{_row(cells)}FROM dbo.mom_moallocate AS a
JOIN dbo.mom_orderdetail AS d ON d.MoDId = a.MoDId
CROSS JOIN dbo.Inventory AS i
JOIN dbo.bas_part AS p ON p.InvCode = i.cInvCode
JOIN (SELECT cInvCode, cWhCode FROM dbo.CurrentStock GROUP BY cInvCode, cWhCode HAVING SUM(ISNULL(iQuantity, 0)) >= 4)
  AS k ON k.cInvCode = i.cInvCode
JOIN dbo.Warehouse AS w ON w.cWhCode = k.cWhCode
WHERE d.Status = 3 AND ISNULL(d.IsWFControlled, 0) = 0 AND a.WIPType = 3 AND a.ProductType = 1
  AND ISNULL(a.ByproductFlag, 0) = 0 AND ISNULL(a.IssQty, 0) = 0 AND a.Qty > 2 AND a.StartDemDate IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.mom_moallocatesub AS s WHERE s.AllocateId = a.AllocateId)
  AND NOT EXISTS (SELECT 1 FROM dbo.mom_moallocate AS o WHERE o.MoDId = a.MoDId AND o.InvCode = i.cInvCode)
  AND i.cInvCode <> d.InvCode AND i.bBomSub = 1 AND i.dEDate IS NULL AND {_PLAIN} AND {_WH}
  AND LTRIM(RTRIM(i.cInvCode)) {_SAFE} AND LTRIM(RTRIM(a.InvCode)) {_SAFE}
ORDER BY d.MoId DESC, a.AllocateId, i.cInvCode, w.cWhCode;
"""


def alloc_need_sql(alloc: str) -> str:
    """子件需用量 Qty。"""
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {_qty('a.Qty')} AS v FROM dbo.mom_moallocate AS a WHERE a.AllocateId = {safe_id(alloc)};\n"


def line_status_sql(line: str) -> str:
    """生产订单行状态：3 审核，4 关闭。"""
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {_text('d.Status')} AS v FROM dbo.mom_orderdetail AS d WHERE d.MoDId = {safe_id(line)};\n"


def _checks(room: int) -> str:
    # 已审核、未入库完毕、来源生产订单的非合并检验单；订单行离满额还差 room 以上，入库不会让 U8 自动关闭订单行。
    # 仓库取该存货入过库的、不管货位的一个。
    return f"""SET NOCOUNT ON;
WITH c AS (
  SELECT TOP (200) q.ID, d.MoDId, d.MoId, w.cWhCode AS wh,
    ISNULL(q.FREGQUANTITY, 0) + ISNULL(q.FCONQUANTIY, 0) - ISNULL(q.FsumQuantity, 0) AS rest
  FROM dbo.QMCHECKVOUCHER AS q
  JOIN dbo.mom_orderdetail AS d ON d.MoDId = q.SOURCEAUTOID
  JOIN dbo.Inventory AS i ON i.cInvCode = q.CINVCODE
  JOIN (SELECT DISTINCT b.cInvCode, r.cWhCode FROM dbo.rdrecords10 AS b JOIN dbo.rdrecord10 AS r ON r.ID = b.ID)
    AS h ON h.cInvCode = q.CINVCODE
  JOIN dbo.Warehouse AS w ON w.cWhCode = h.cWhCode
  WHERE q.CVOUCHTYPE = N'QM04' AND q.CSOURCE = N'生产订单' AND ISNULL(q.CVERIFIER, N'') <> N''
    AND ISNULL(q.BPROINFLAG, 0) = 0 AND ISNULL(q.BMERGECHECKFLAG, 0) = 0 AND ISNULL(q.CBATCH, N'') = N''
    AND d.Status = 3 AND ISNULL(d.Qty, 0) - ISNULL(d.QualifiedInQty, 0) > {int(room)} AND {_PLAIN} AND {_WH}
  ORDER BY q.ID DESC, w.cWhCode
)
"""


def two_checks_sql() -> str:
    # 两张检验单各剩 >= 2，同一个仓库：检验单 ID|MoDId|检验单 ID|MoDId|仓库。
    cells = (_text("x.ID"), _text("x.MoDId"), _text("y.ID"), _text("y.MoDId"), _text("x.wh"))
    return (
        _checks(2) + _row(cells) + "FROM c AS x JOIN c AS y ON y.wh = x.wh AND y.ID < x.ID AND y.MoDId <> x.MoDId\n"
        "WHERE x.rest >= 2 AND y.rest >= 2 ORDER BY x.ID DESC, y.ID DESC;\n"
    )


def over_check_sql() -> str:
    # 剩余 >= 1 的检验单，入库后可能满额关闭订单行：检验单 ID|MoDId|仓库|检验单剩余|MoId。
    cells = (_text("c.ID"), _text("c.MoDId"), _text("c.wh"), _qty("c.rest"), _text("c.MoId"))
    return _checks(0) + _row(cells) + "FROM c WHERE c.rest >= 1 ORDER BY c.rest, c.ID DESC;\n"


def _level(column: str, table: str, key: str, ids: Sequence[str]) -> str:
    return " + N'|' + ".join(
        _qty(f"(SELECT MAX(t.{column}) FROM dbo.{table} AS t WHERE t.{key} = {safe_id(one)})") for one in ids
    )


def issued_sql(allocs: Sequence[str]) -> str:
    """各子件的已领数量 IssQty，依次用 | 隔开。"""
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + _level("IssQty", "mom_moallocate", "AllocateId", allocs) + " AS v;\n"


def received_sql(checks: Sequence[str], lines: Sequence[str]) -> str:
    """各检验单的累计入库 FsumQuantity，再是各订单行的合格入库 QualifiedInQty。"""
    expr = _level("FsumQuantity", "QMCHECKVOUCHER", "ID", checks) + " + N'|' + "
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + _level("QualifiedInQty", "mom_orderdetail", "MoDId", lines) + " AS v;\n"


def out_doc_sql(doc: str) -> str:
    """材料出库单：行数|订单数|iProOrderId 是第一行的订单|表头订单号|数量合计|红蓝标记。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(10), COUNT(*)) + N'|' + CONVERT(varchar(10), COUNT(DISTINCT d.MoId)) + N'|'
  + MAX(CASE WHEN b.irowno = 1 AND h.iproorderid = d.MoId THEN N'1' ELSE N'0' END) + N'|' + ISNULL(MAX(LTRIM(RTRIM(h.cMPoCode))), N'')
  + N'|' + {_qty("SUM(b.iQuantity)")} + N'|' + CONVERT(varchar(5), ISNULL(MAX(CONVERT(int, h.bredvouch)), 0)) AS v
FROM dbo.rdrecords11 AS b JOIN dbo.rdrecord11 AS h ON h.ID = b.ID
LEFT JOIN dbo.mom_moallocate AS a ON a.AllocateId = b.iMPoIds LEFT JOIN dbo.mom_orderdetail AS d ON d.MoDId = a.MoDId
WHERE b.ID = {safe_id(doc)};
"""


def in_doc_sql(doc: str) -> str:
    """产成品入库单：行数|订单行数|检验单数|表头订单号|数量合计|红蓝标记。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(10), COUNT(*)) + N'|' + CONVERT(varchar(10), COUNT(DISTINCT b.iMPoIds)) + N'|'
  + CONVERT(varchar(10), COUNT(DISTINCT NULLIF(b.iCheckIdBaks, 0))) + N'|' + ISNULL(MAX(LTRIM(RTRIM(h.cMPoCode))), N'')
  + N'|' + {_qty("SUM(b.iQuantity)")} + N'|' + CONVERT(varchar(5), ISNULL(MAX(CONVERT(int, h.bredvouch)), 0)) AS v
FROM dbo.rdrecords10 AS b JOIN dbo.rdrecord10 AS h ON h.ID = b.ID WHERE b.ID = {safe_id(doc)};
"""


def sub_line_sql(doc: str) -> str:
    """替代料出库行：存货|替代标记|被替代数量|U8 建的子件行存货|子件行已领数量。"""
    cells = (_text("b.cInvCode"), "CONVERT(varchar(5), ISNULL(CONVERT(int, b.bsupersede), 0))", _qty("b.isupersedeqty"),
             _text("a.InvCode"), _qty("a.IssQty"))
    return f"""SET NOCOUNT ON;
{_row(cells)}FROM dbo.rdrecords11 AS b JOIN dbo.mom_moallocate AS a ON a.AllocateId = b.iMPoIds
WHERE b.ID = {safe_id(doc)} ORDER BY b.irowno;
"""


def sub_alloc_sql(doc: str) -> str:
    """单据第一行的子件 AllocateId。"""
    return f"""SET NOCOUNT ON;
{_row((_text("b.iMPoIds"),))}FROM dbo.rdrecords11 AS b WHERE b.ID = {safe_id(doc)} ORDER BY b.irowno;
"""


def line_ids_sql(kind: str, doc: str) -> str:
    """单据各行主键，按行号。"""
    table = {"material_out": "rdrecords11", "product_in": "rdrecords10"}[kind]
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(20), b.AutoID) AS v FROM dbo.{table} AS b WHERE b.ID = {safe_id(doc)} ORDER BY b.irowno;
"""


def mfg_sources_samples() -> list[tuple[str, str]]:
    return [
        ("mfg-two-orders", two_orders_sql()),
        ("mfg-one-alloc", one_alloc_sql()),
        ("mfg-substitute", substitute_sql()),
        ("mfg-two-checks", two_checks_sql()),
        ("mfg-over-check", over_check_sql()),
        ("mfg-issued", issued_sql(("100", "200"))),
        ("mfg-received", received_sql(("100", "200"), ("300", "400"))),
        ("mfg-out-doc", out_doc_sql("100")),
        ("mfg-in-doc", in_doc_sql("100")),
        ("mfg-sub-line", sub_line_sql("100")),
        ("mfg-sub-alloc", sub_alloc_sql("100")),
        ("mfg-alloc-need", alloc_need_sql("100")),
        ("mfg-line-status", line_status_sql("100")),
        ("mfg-line-ids", line_ids_sql("material_out", "100")),
    ]
