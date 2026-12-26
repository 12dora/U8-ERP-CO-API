"""材料出库参照限额领料单用例（limit_issue_gen）的挑单、回读和选项改写 SQL。

挑单返回一行 ROW:a|b|…，挑不到返回空；编码只接受 [0-9A-Za-z._-]，id 只接受正整数（safe_id），再拼进 SQL。
"""

from __future__ import annotations

import re

from co.e2e.casespec.mfg_sources_sql import _PLAIN, _SAFE, _WH, _qty, _text
from co.e2e.casespec.stock_misc_sql import safe_id

_CODE = re.compile(r"^[0-9A-Za-z._-]{1,60}\Z")
_OPTION = "cSysID = N'ST' AND cName = N'bOverMatchOut'"
_VALUES = ("True", "False", "")
_BATCH = _PLAIN.replace("ISNULL(i.bInvBatch, 0) = 0", "ISNULL(i.bInvBatch, 0) = 1")
KINDS = {"plain": _PLAIN, "batch": _BATCH}


def _safe(code: str) -> str:
    if _CODE.fullmatch(code) is None:
        raise ValueError("编码不合法")
    return code


def stock_sql(kind: str) -> str:
    """不管货位的仓库里可用量不少于 10 的生产耗用存货，每行 仓库|存货|批号，同一仓库的排在一起。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (40) N'ROW:' + {_text('s.cWhCode')} + N'|' + {_text('s.cInvCode')} + N'|' + {_text("ISNULL(s.cBatch, N'')")} AS v
FROM dbo.CurrentStock AS s
JOIN dbo.Inventory AS i ON i.cInvCode = s.cInvCode
JOIN dbo.Warehouse AS w ON w.cWhCode = s.cWhCode
WHERE ISNULL(s.iQuantity, 0) - ISNULL(s.fOutQuantity, 0) >= 10 AND ISNULL(i.bComsume, 0) = 1 AND i.dEDate IS NULL
  AND {KINDS[kind]} AND {_WH} AND s.cInvCode {_SAFE} AND ISNULL(s.cBatch, N'') {_SAFE}
ORDER BY s.cWhCode, s.cInvCode, s.cBatch;
"""


def other_wh_sql(wh: str) -> str:
    """另一个不管货位的仓库。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {_text('w.cWhCode')} AS v FROM dbo.Warehouse AS w
WHERE {_WH} AND w.dWhEndDate IS NULL AND w.cWhCode <> N'{_safe(wh)}' ORDER BY w.cWhCode;
"""


def position_sql() -> str:
    """货位仓库|末级货位。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {_text('w.cWhCode')} + N'|' + {_text('p.cPosCode')} AS v
FROM dbo.Warehouse AS w JOIN dbo.Position AS p ON p.cWhCode = w.cWhCode AND ISNULL(p.bPosEnd, 0) = 1
WHERE ISNULL(w.bWhPos, 0) = 1 AND ISNULL(w.bFreeze, 0) = 0 AND w.dWhEndDate IS NULL AND w.cWhCode {_SAFE} AND p.cPosCode {_SAFE}
ORDER BY w.cWhCode, p.cPosCode;
"""


def position_qty_sql(wh: str, inv: str, pos: str) -> str:
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + {_qty('SUM(ISNULL(p.iQuantity, 0))')} AS v FROM dbo.InvPositionSum AS p
WHERE p.cWhCode = N'{_safe(wh)}' AND p.cInvCode = N'{_safe(inv)}' AND p.cPosCode = N'{_safe(pos)}';
"""


def product_sql() -> str:
    """产品|末级部门。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {_text('i.cInvCode')} + N'|' + {_text('d.cDepCode')} AS v
FROM dbo.Inventory AS i
CROSS JOIN (SELECT TOP (1) cDepCode FROM dbo.Department WHERE bDepEnd = 1 AND dDepEndDate IS NULL AND cDepCode {_SAFE} ORDER BY cDepCode) AS d
WHERE ISNULL(i.bSelf, 0) = 1 AND i.dEDate IS NULL AND {_PLAIN} AND i.cInvCode {_SAFE}
ORDER BY i.cInvCode;
"""


def lines_sql(doc: str) -> str:
    """每行 行 id|累计已出库数量|本轮出库单号是否为空。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + CONVERT(varchar(20), b.AutoID) + N'|' + {_qty('b.iSumActiQuantity')} + N'|'
  + CASE WHEN ISNULL(b.cCode, N'') = N'' THEN N'1' ELSE N'0' END AS v
FROM dbo.MatchVouchs AS b WHERE b.ID = {safe_id(doc)} ORDER BY b.AutoID;
"""


def out_sql(out: str) -> str:
    """每行 仓库|存货|数量|件数是否符合换算率|批号|项目大类|项目|子件|限额领料单行|件数|行 id。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + {_text('h.cWhCode')} + N'|' + {_text('b.cInvCode')} + N'|' + {_qty('b.iQuantity')} + N'|'
  + CASE WHEN ISNULL(b.iinvexchrate, 0) = 0 THEN CASE WHEN ISNULL(b.iNum, 0) = 0 THEN N'1' ELSE N'0' END
         WHEN ABS(b.iNum * b.iinvexchrate - b.iQuantity) < 0.01 THEN N'1' ELSE N'0' END
  + N'|' + {_text("ISNULL(b.cBatch, N'')")} + N'|' + {_text("ISNULL(b.cItem_class, N'')")} + N'|' + {_text("ISNULL(b.cItemCode, N'')")}
  + N'|' + CONVERT(varchar(20), ISNULL(b.iMPoIds, 0)) + N'|' + CONVERT(varchar(20), ISNULL(b.iTrIds, 0))
  + N'|' + {_qty('b.iNum')} + N'|' + CONVERT(varchar(20), b.AutoID) AS v
FROM dbo.rdrecord11 AS h JOIN dbo.rdrecords11 AS b ON b.ID = h.ID WHERE h.ID = {safe_id(out)} ORDER BY b.AutoID;
"""


def alloc_sql(alloc: str) -> str:
    """子件：存货|订单号|产品。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + {_text('a.InvCode')} + N'|' + {_text('m.MoCode')} + N'|' + {_text('d.InvCode')} AS v
FROM dbo.mom_moallocate AS a JOIN dbo.mom_orderdetail AS d ON d.MoDId = a.MoDId JOIN dbo.mom_order AS m ON m.MoId = d.MoId
WHERE a.AllocateId = {safe_id(alloc)};
"""


def option_sql() -> str:
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + ISNULL(CONVERT(nvarchar(20), cValue), N'') AS v FROM dbo.AccInformation WHERE {_OPTION};\n"


def _write(statement: str) -> str:
    return f"SET NOCOUNT ON;\n{statement}\nSELECT N'ROW:' + CONVERT(nvarchar(20), @@ROWCOUNT) AS v;\n"


def option_set_sql(value: str) -> str:
    if value not in _VALUES:
        raise ValueError("选项值不合法")
    return _write(f"UPDATE dbo.AccInformation SET cValue = N'{value}' WHERE {_OPTION};")


def excess_sql(inv: str) -> str:
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + ISNULL(CONVERT(varchar(40), fOutExcess), N'') AS v FROM dbo.Inventory WHERE cInvCode = N'{_safe(inv)}';\n"


def excess_set_sql(inv: str, value: str) -> str:
    """value 为空时清空出库超额上限。"""
    text = "NULL" if value == "" else str(float(value))
    return _write(f"UPDATE dbo.Inventory SET fOutExcess = {text} WHERE cInvCode = N'{_safe(inv)}';")


def plan_num_sql(doc: str) -> str:
    """每行计划件数。"""
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {_qty('b.iPlanNum')} AS v FROM dbo.MatchVouchs AS b WHERE b.ID = {safe_id(doc)} ORDER BY b.AutoID;\n"


def clear_rows_sql(doc: str) -> str:
    """把限额领料单各行的行号清空（U8 允许没有行号的明细）。"""
    return _write(f"UPDATE dbo.MatchVouchs SET irowno = NULL WHERE ID = {safe_id(doc)};")


def lookalike_sql(out: str, doc: str) -> str:
    """把一张无来源材料出库单的业务类型、业务单号改成与限额领料单生成的一样；来源 cSource 不变，仍不是它生成的。"""
    return _write(f"UPDATE r SET cBusType = N'限额领料', cBusCode = m.cVouchCode FROM dbo.rdrecord11 AS r JOIN dbo.MatchVouch AS m ON m.ID = {safe_id(doc)}"
                  f" WHERE r.ID = {safe_id(out)};")


def restore_look_sql(out: str) -> str:
    return _write(f"UPDATE dbo.rdrecord11 SET cBusType = N'领料', cBusCode = NULL WHERE ID = {safe_id(out)};")


def bins_sql(out: str) -> str:
    """材料出库单的货位记录条数。"""
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), COUNT(*)) AS v FROM dbo.InvPosition WHERE RdID = {safe_id(out)} AND cvouchtype = N'11';\n"


def limit_issue_gen_samples() -> list[tuple[str, str]]:
    rows = [("li_stock_" + kind, stock_sql(kind)) for kind in KINDS]
    rows += [("li_product", product_sql()), ("li_lines", lines_sql("1")), ("li_out", out_sql("1")), ("li_alloc", alloc_sql("1"))]
    rows += [("li_other_wh", other_wh_sql("W01")), ("li_position", position_sql()), ("li_position_qty", position_qty_sql("W01", "I0001", "P01"))]
    rows += [("li_plan_num", plan_num_sql("1")), ("li_bins", bins_sql("1"))]
    return rows + [("li_option", option_sql()), ("li_excess", excess_sql("I0001"))]
