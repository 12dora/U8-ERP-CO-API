"""非标准生产订单、带子件的生产订单新增用例（mo_create_nonstd）的挑单与回读 SQL。

MON_PACKS 进挑单，has_mon / mon_sql 进 stash / pred 的回读，mon_samples() 进样例 SQL（接线在 wiring）。
"""

from __future__ import annotations

from co.e2e.casespec.mo_close_sql import safe_id

# 简单存货：未停用、没有自由项、没有批次、没有单位组、不是模型、编码不超过 12 位且只含字母数字。
_PLAIN = """(i.dEDate IS NULL OR i.dEDate > DATEADD(day, 1, CONVERT(date, GETDATE())))
    AND ISNULL(i.bFree1, 0) = 0 AND ISNULL(i.bFree2, 0) = 0 AND ISNULL(i.bFree3, 0) = 0 AND ISNULL(i.bFree4, 0) = 0
    AND ISNULL(i.bFree5, 0) = 0 AND ISNULL(i.bFree6, 0) = 0 AND ISNULL(i.bFree7, 0) = 0 AND ISNULL(i.bFree8, 0) = 0
    AND ISNULL(i.bFree9, 0) = 0 AND ISNULL(i.bFree10, 0) = 0
    AND ISNULL(i.iGroupType, 0) = 0 AND ISNULL(i.bATOModel, 0) = 0 AND ISNULL(i.bInvModel, 0) = 0
    AND LEN(i.cInvCode) <= 12 AND i.cInvCode NOT LIKE N'%[^0-9A-Za-z]%'"""


def mon_src_sql() -> str:
    # 母件：允许生产订单、要质检的存货，先取非自制件（标准订单不收）。两个子件：允许做 BOM 子件、不是母件也不是自制件的存货。
    # 仓库：不管货位、未停用。母件|子件一|子件二|仓库。
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + RTRIM(i.cInvCode) + N'|' + c.c1 + N'|' + c.c2 + N'|' + w.code AS v
FROM dbo.Inventory AS i
CROSS APPLY (
  SELECT MIN(x.code) AS c1, MAX(x.code) AS c2
  FROM (SELECT TOP (2) RTRIM(s.cInvCode) AS code FROM dbo.Inventory AS s
        WHERE s.bBomSub = 1 AND ISNULL(s.bSelf, 0) = 0 AND s.cInvCode <> i.cInvCode
          AND EXISTS (SELECT 1 FROM dbo.Inventory AS i WHERE i.cInvCode = s.cInvCode AND {_PLAIN})
        ORDER BY s.cInvCode) AS x
) AS c
CROSS JOIN (SELECT TOP (1) RTRIM(h.cWhCode) AS code FROM dbo.Warehouse AS h
            WHERE ISNULL(h.bWhPos, 0) = 0 AND h.dWhEndDate IS NULL AND h.cWhCode NOT LIKE N'%[^0-9A-Za-z]%'
            ORDER BY h.cWhCode) AS w
WHERE i.bProductBill = 1 AND i.bPropertyCheck = 1 AND {_PLAIN}
  AND c.c1 IS NOT NULL AND c.c1 <> c.c2
ORDER BY ISNULL(i.bSelf, 0), i.cInvCode;
"""


MON_KEYS = ("mon_inv", "mon_c1", "mon_c2", "mon_wh")
MON_PACKS = (("mon_inv", MON_KEYS, (False,) * len(MON_KEYS), mon_src_sql),)


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _q(col: str) -> str:
    return f"CONVERT(varchar(30), CONVERT(decimal(20, 2), ISNULL({col}, 0)))"


def _line(doc: str, _bag: dict[str, str]) -> str:
    # 唯一一行：订单类型|有没有订单类别|行自定义项 22|批号。
    expr = (
        "MAX(CONVERT(varchar(4), d.MoClass)) + N'|' + MAX(CASE WHEN d.MoTypeId IS NULL THEN N'0' ELSE N'1' END)"
        " + N'|' + MAX(ISNULL(d.Define22, N'')) + N'|' + MAX(ISNULL(d.MoLotCode, N''))"
    )
    return _one(expr, f"FROM dbo.mom_orderdetail AS d WHERE d.MoId = {safe_id(doc)}")


def _line_id(doc: str, _bag: dict[str, str]) -> str:
    return _one("CONVERT(varchar(20), MAX(d.MoDId))", f"FROM dbo.mom_orderdetail AS d WHERE d.MoId = {safe_id(doc)}")


def _declared(doc: str, _bag: dict[str, str]) -> str:
    return _one(_q("MAX(d.DeclaredQty)"), f"FROM dbo.mom_orderdetail AS d WHERE d.MoId = {safe_id(doc)}")


def _comp(seq: int):
    # 按子件行号取一个子件：数量|用量分子|用量分母|损耗率|供应类型|自定义项 22|仓库与挑单相同|需求日期等于开工日期。
    def build(doc: str, bag: dict[str, str]) -> str:
        wh = bag.get("mon_wh", "")
        if wh and not (wh.isascii() and wh.isalnum()):
            raise ValueError("仓库编码不合法")
        expr = (
            f"{_q('MAX(a.Qty)')} + N'|' + {_q('MAX(a.BaseQtyN)')} + N'|' + {_q('MAX(a.BaseQtyD)')} + N'|' + {_q('MAX(a.CompScrap)')}"
            f" + N'|' + CONVERT(varchar(4), MAX(a.WIPType)) + N'|' + MAX(ISNULL(a.Define22, N''))"
            f" + N'|' + MAX(CASE WHEN a.WhCode = N'{wh}' THEN N'1' ELSE N'0' END)"
            " + N'|' + MAX(CASE WHEN a.StartDemDate = m.StartDate THEN N'1' ELSE N'0' END)"
        )
        frm = (
            "FROM dbo.mom_moallocate AS a JOIN dbo.mom_orderdetail AS d ON d.MoDId = a.MoDId"
            f" JOIN dbo.mom_morder AS m ON m.MoDId = d.MoDId WHERE d.MoId = {safe_id(doc)} AND a.SortSeq = {seq}"
        )
        return _one(expr, frm)

    return build


_READBACK = {"mon_line": _line, "mon_mod": _line_id, "mon_decl": _declared, "mon_comp1": _comp(10), "mon_comp2": _comp(15)}


def has_mon(name: str) -> bool:
    return name in _READBACK


def mon_sql(name: str, doc_id: str, bag: dict[str, str]) -> str:
    builder = _READBACK.get(name)
    if builder is None:
        raise ValueError("未知 SQL")
    return builder(doc_id, bag)


def mon_samples() -> list[tuple[str, str]]:
    rows = [("mfg-mon-inv", mon_src_sql())]
    rows.extend(("mfg-" + name.replace("_", "-"), fn("100", {})) for name, fn in _READBACK.items())
    return rows
