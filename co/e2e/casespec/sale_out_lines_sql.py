"""销售出库按行生单（sale_out_lines）的挑单、回读和造数 SQL。

造数只有三处：excess_set_sql 改挑中存货的出库超额上限（用例结束前还原），qa_flag_sql 改用例自建发货行的「需要发货检验」标记，
freeze_sql 冻结挑中的第二个仓库（挑单只取未冻结的，用例结束前按原值写回）。
编码只接受 [0-9A-Za-z._-]（safe_lot），id 只接受正整数（safe_id）。挑单返回一行 ROW:a|b|…，挑不到返回空。
"""

from __future__ import annotations

import re

from co.e2e.casespec.sale_out_trim_sql import _bit, _one, _plain_stock, _qty
from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import _SAFE, _sale_inv, _so_template, _template_cols, safe_lot

_RATIO = re.compile(r"^[0-9]{1,6}(\.[0-9]{1,10})?\Z")
_OPTIONS = ("bCanModifySaleoutWh", "bOverDispOut", "bSaleOutCheck")


def option_sql(name: str) -> str:
    """库存选项的原值：1|<cValue>；账套没有这个选项时没有行。"""
    if name not in _OPTIONS:
        raise ValueError("没有登记的库存选项：" + name)
    return _one("N'1|' + ISNULL(o.cValue, N'')", f"FROM dbo.AccInformation AS o WHERE o.cSysID = N'ST' AND o.cName = N'{name}'")


def _pick(groups: str, where: str, extra: str = "", col: str = "", order: str = "") -> str:
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {_template_cols()}{col} AS v
FROM dbo.Warehouse AS w
JOIN dbo.Inventory AS i ON EXISTS (SELECT 1 FROM dbo.CurrentStock AS e WHERE e.cWhCode = w.cWhCode AND e.cInvCode = i.cInvCode)
{_so_template()}
{extra}WHERE ISNULL(w.bWhPos, 0) = 0
  AND {_sale_inv(0, groups)}
  AND {where}
ORDER BY {order}w.cWhCode, i.cInvCode;
"""


def plain_pick_sql() -> str:
    # 不管货位的仓库里可用量 >= 4 的可销售简单存货，有固定换算的优先（件数也要比较）。客户|销售类型|部门|业务员|存货|仓库。
    return _pick("0,1", f"{_plain_stock('w.cWhCode')} >= 4", order="ISNULL(i.iGroupType, 0) DESC, ")


def short_pick_sql() -> str:
    # 同一存货在仓库 1 可用量 >= 1，在另一个不管货位的仓库 2 里没有可用量也没有现存量。…|存货|仓库 1|仓库 2。
    empty = f"""CROSS APPLY (SELECT TOP (1) x.cWhCode FROM dbo.Warehouse AS x
  WHERE x.cWhCode <> w.cWhCode AND ISNULL(x.bWhPos, 0) = 0 AND ISNULL(x.bFreeze, 0) = 0 AND x.dWhEndDate IS NULL
    AND LTRIM(RTRIM(x.cWhCode)) {_SAFE}
    AND NOT EXISTS (SELECT 1 FROM dbo.CurrentStock AS z WHERE z.cWhCode = x.cWhCode AND z.cInvCode = i.cInvCode AND ISNULL(z.iQuantity, 0) > 0)
  ORDER BY x.cWhCode) AS w2
"""
    return _pick("0", f"{_plain_stock('w.cWhCode')} >= 1", empty, " + N'|' + LTRIM(RTRIM(w2.cWhCode))")


def stock_state_sql(wh: str, inv: str) -> str:
    """该仓库、存货（无批号）的 现存量|待出库数量。"""
    frm = (
        f"FROM dbo.CurrentStock AS c WHERE c.cWhCode = N'{safe_lot(wh)}' AND c.cInvCode = N'{safe_lot(inv)}'"
        " AND ISNULL(c.cBatch, N'') = N''"
    )
    return _one(_qty("SUM(c.iQuantity)") + " + N'|' + " + _qty("SUM(c.fOutQuantity)"), frm)


def doc_code_sql(doc: str) -> str:
    """销售出库单的单号。"""
    return _one("LTRIM(RTRIM(r.cCode))", f"FROM dbo.rdrecord32 AS r WHERE r.ID = {safe_id(doc)}")


def excess_sql(inv: str) -> str:
    """存货的出库超额上限：1|<fOutExcess>，没有设置时后一段为空。"""
    expr = "N'1|' + ISNULL(CONVERT(varchar(40), CONVERT(decimal(20,6), i.fOutExcess)), N'')"
    return _one(expr, f"FROM dbo.Inventory AS i WHERE i.cInvCode = N'{safe_lot(inv)}'")


def excess_set_sql(inv: str, value: str) -> str:
    """改出库超额上限，空串为 NULL；一行：<改动行数>。"""
    if value and _RATIO.fullmatch(value) is None:
        raise ValueError("出库超额上限不合法")
    return f"""SET NOCOUNT ON;
UPDATE dbo.Inventory SET fOutExcess = {value or "NULL"} WHERE cInvCode = N'{safe_lot(inv)}';
SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;
"""


def qa_flag_sql(dl: str, line: str, on: bool) -> str:
    """改自建发货行的「需要发货检验」标记；一行：<改动行数>。"""
    return f"""SET NOCOUNT ON;
UPDATE dbo.DispatchLists SET bQANeedCheck = {1 if on else 0} WHERE DLID = {safe_id(dl)} AND iDLsID = {safe_id(line)};
SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;
"""


def frozen_sql(wh: str) -> str:
    """仓库冻结标记的原值：1|<bFreeze>，NULL 时后一段为空。"""
    expr = "N'1|' + ISNULL(CONVERT(varchar(1), w.bFreeze), N'')"
    return _one(expr, f"FROM dbo.Warehouse AS w WHERE w.cWhCode = N'{safe_lot(wh)}'")


def freeze_sql(wh: str, value: str) -> str:
    """写仓库的冻结标记（1、0，空串为 NULL）；一行：<改动行数>。"""
    return f"""SET NOCOUNT ON;
UPDATE dbo.Warehouse SET bFreeze = {_bit(value)} WHERE cWhCode = N'{safe_lot(wh)}';
SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;
"""


def sale_out_lines_samples() -> list[tuple[str, str]]:
    return [
        ("sol-option", option_sql("bCanModifySaleoutWh")),
        ("sol-plain-pick", plain_pick_sql()),
        ("sol-short-pick", short_pick_sql()),
        ("sol-stock-state", stock_state_sql("W01", "I0001")),
        ("sol-doc-code", doc_code_sql("100")),
        ("sol-excess", excess_sql("I0001")),
        ("sol-excess-set", excess_set_sql("I0001", "0.5")),
        ("sol-qa-flag", qa_flag_sql("100", "101", True)),
        ("sol-frozen", frozen_sql("W01")),
        ("sol-freeze", freeze_sql("W01", "1")),
    ]
