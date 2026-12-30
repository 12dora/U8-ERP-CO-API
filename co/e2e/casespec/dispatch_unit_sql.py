"""发货单生单与修改指定销售单位（dispatch_unit）的挑单与回读 SQL。

只读；标识符是常量，id 只接受正整数（safe_id）。挑单返回一行 ROW:a|b|…，挑不到返回空。
"""

from __future__ import annotations

from decimal import ROUND_HALF_UP, Decimal, InvalidOperation

from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import _avail, _sale_inv, _so_template, _template_cols

_STOCK_MIN = 4
_SAFE = "NOT LIKE N'%[^0-9A-Za-z._-]%'"


def _num(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,6), ISNULL({expr}, 0)))"


def _money(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,2), ISNULL({expr}, 0)))"


def _raw_num(expr: str) -> str:
    """保留档案 / 表列原有小数位，不在 SQL 端截断为 6 位。"""
    return f"CONVERT(varchar(40), ISNULL({expr}, 0))"


def pick_sql() -> str:
    """不管货位且无批号可用量 >= 4 的固定换算（iGroupType=1）可销售存货，配同组另选单位与他组单位。

    一行：客户|销售类型|部门|业务员|存货|仓库|主单位|同组另一单位|同组另一单位换算率|他组单位。
    """
    stock = _avail("c.cWhCode = w.cWhCode AND c.cInvCode = i.cInvCode AND ISNULL(c.cBatch, N'') = N''")
    cols = (
        _template_cols()
        + " + N'|' + LTRIM(RTRIM(i.cComUnitCode))"
        + " + N'|' + LTRIM(RTRIM(alt.cComunitCode))"
        + " + N'|' + "
        + _raw_num("alt.iChangRate")
        + " + N'|' + LTRIM(RTRIM(fgn.cComunitCode))"
    )
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + {cols} AS v
FROM dbo.Warehouse AS w
JOIN dbo.Inventory AS i ON EXISTS (SELECT 1 FROM dbo.CurrentStock AS e WHERE e.cWhCode = w.cWhCode AND e.cInvCode = i.cInvCode)
{_so_template()}
CROSS APPLY (
  SELECT TOP (1) u.cComunitCode, u.iChangRate FROM dbo.ComputationUnit AS u
  WHERE u.cGroupCode = i.cGroupCode AND u.cComunitCode <> i.cComUnitCode
    AND ISNULL(u.iChangRate, 0) > 0 AND u.iChangRate <> 1
    AND LTRIM(RTRIM(u.cComunitCode)) {_SAFE}
  ORDER BY u.cComunitCode
) AS alt
CROSS APPLY (
  SELECT TOP (1) u.cComunitCode FROM dbo.ComputationUnit AS u
  WHERE u.cGroupCode <> i.cGroupCode AND LTRIM(RTRIM(u.cComunitCode)) {_SAFE}
  ORDER BY u.cComunitCode
) AS fgn
WHERE ISNULL(w.bWhPos, 0) = 0
  AND {_sale_inv(0, groups="1")}
  AND LTRIM(RTRIM(i.cComUnitCode)) {_SAFE}
  AND {stock} >= {_STOCK_MIN}
ORDER BY w.cWhCode, i.cInvCode;
"""


def so_lines_sql(so: str) -> str:
    """订单行（按 iSOsID）：iSOsID|cUnitID|iInvExchRate|iQuantity|iNum|iMoney|iTax|iSum|iFHQuantity|iFHNum。"""
    expr = (
        "CONVERT(varchar(20), d.iSOsID) + N'|' + ISNULL(LTRIM(RTRIM(d.cUnitID)), N'')"
        + " + N'|' + "
        + _raw_num("d.iInvExchRate")
        + " + N'|' + "
        + _num("d.iQuantity")
        + " + N'|' + "
        + _num("d.iNum")
        + " + N'|' + "
        + _money("d.iMoney")
        + " + N'|' + "
        + _money("d.iTax")
        + " + N'|' + "
        + _money("d.iSum")
        + " + N'|' + "
        + _num("d.iFHQuantity")
        + " + N'|' + "
        + _num("d.iFHNum")
    )
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {expr} AS v\nFROM dbo.SO_SODetails AS d WHERE d.ID = {safe_id(so)} ORDER BY d.iSOsID;\n"


def disp_lines_sql(dl: str) -> str:
    """发货单行（按 iDLsID）：iDLsID|iSOsID|cUnitID|iInvExchRate|iQuantity|iNum|iMoney|iTax|iSum。"""
    expr = (
        "CONVERT(varchar(20), x.iDLsID) + N'|' + CONVERT(varchar(20), ISNULL(x.iSOsID, 0))"
        + " + N'|' + ISNULL(LTRIM(RTRIM(x.cUnitID)), N'')"
        + " + N'|' + "
        + _raw_num("x.iInvExchRate")
        + " + N'|' + "
        + _num("x.iQuantity")
        + " + N'|' + "
        + _num("x.iNum")
        + " + N'|' + "
        + _money("x.iMoney")
        + " + N'|' + "
        + _money("x.iTax")
        + " + N'|' + "
        + _money("x.iSum")
    )
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + "
        + expr
        + f" AS v\nFROM dbo.DispatchLists AS x WHERE x.DLID = {safe_id(dl)} ORDER BY x.iDLsID;\n"
    )


def out_lines_sql(rd: str) -> str:
    """销售出库单行（按 AutoID）：iDLsID|cAssUnit|iinvexchrate|iQuantity|iNum。"""
    expr = (
        "CONVERT(varchar(20), ISNULL(r.iDLsID, 0))"
        + " + N'|' + ISNULL(LTRIM(RTRIM(r.cAssUnit)), N'')"
        + " + N'|' + "
        + _raw_num("r.iinvexchrate")
        + " + N'|' + "
        + _num("r.iQuantity")
        + " + N'|' + "
        + _num("r.iNum")
    )
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + "
        + expr
        + f" AS v\nFROM dbo.rdrecords32 AS r WHERE r.ID = {safe_id(rd)} ORDER BY r.AutoID;\n"
    )


def disp_stamp_sql(dl: str) -> str:
    """发货单表头修改戳（单行）：cModifier|dmoddate|ufts。"""
    expr = (
        "ISNULL(LTRIM(RTRIM(h.cModifier)), N'')"
        + " + N'|' + ISNULL(CONVERT(varchar(10), h.dmoddate, 23), N'')"
        + " + N'|' + CONVERT(varchar(20), CONVERT(bigint, h.ufts))"
    )
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + {expr} AS v\nFROM dbo.DispatchList AS h WHERE h.DLID = {safe_id(dl)};\n"


def inv_lines_sql(sbv: str) -> str:
    """销售发票行（按 AutoID）：iDLsID|cUnitID|iInvExchRate|iQuantity|iNum|iMoney|iTax|iSum。"""
    expr = (
        "CONVERT(varchar(20), ISNULL(b.iDLsID, 0))"
        + " + N'|' + ISNULL(LTRIM(RTRIM(b.cUnitID)), N'')"
        + " + N'|' + "
        + _raw_num("b.iInvExchRate")
        + " + N'|' + "
        + _num("b.iQuantity")
        + " + N'|' + "
        + _num("b.iNum")
        + " + N'|' + "
        + _money("b.iMoney")
        + " + N'|' + "
        + _money("b.iTax")
        + " + N'|' + "
        + _money("b.iSum")
    )
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + "
        + expr
        + f" AS v\nFROM dbo.SaleBillVouchs AS b WHERE b.SBVID = {safe_id(sbv)} ORDER BY b.AutoID;\n"
    )


def expected_pieces(qty: Decimal, rate: Decimal) -> Decimal:
    """与桥 SoUnits.Pieces 同口径：qty / rate，6 位小数四舍五入（AwayFromZero）。"""
    return (qty / rate).quantize(Decimal("0.000001"), rounding=ROUND_HALF_UP)


def same_dec(got: str, want: Decimal, tol: Decimal = Decimal("0")) -> bool:
    try:
        return abs(Decimal(got.strip()) - want) <= tol
    except (InvalidOperation, AttributeError):
        return False


def dispatch_unit_samples() -> list[tuple[str, str]]:
    return [
        ("du-pick", pick_sql()),
        ("du-so-lines", so_lines_sql("100")),
        ("du-disp-lines", disp_lines_sql("100")),
        ("du-disp-stamp", disp_stamp_sql("100")),
        ("du-inv-lines", inv_lines_sql("100")),
        ("du-out-lines", out_lines_sql("100")),
    ]
