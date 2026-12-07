"""领料申请单（material_app）的挑单与回读 SQL。

MA_PACKS 进挑单，has_ma / ma_sql 进 stash / pred 的回读，ma_samples() 进样例 SQL（接线在 wiring 汇总模块）。
挑单沿用形态转换单的（不管货位的仓库、其中两种有现存量的简单存货、一个末级部门）；参照生产订单的用例沿用 mo_alloc。
标识符都是常量，id 只接受正整数再拼进 SQL；挑出的编码只进请求正文，不拼进 SQL。
"""

from __future__ import annotations

from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.stock_other_docs_sql import sm_av_sql

# 挑单登记（同 returns_misc_sql.CUSTOM_PACKS 的形状）：前导键、按 | 拆开的键、是否必须是正整数 id、SQL。
# 仓库|存货|另一种存货|部门。
MA_PACKS = (("ma_wh", ("ma_wh", "ma_inv", "ma_inv2", "ma_dep"), (False, False, False, False), sm_av_sql),)


# ---- 回读 ----


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _qty(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL({expr}, 0)))"


def _lines(doc: str) -> str:
    return f"FROM dbo.MaterialAppVouchs AS b WHERE b.ID = {safe_id(doc)}"


def _line(doc: str, _bag: dict[str, str]) -> str:
    return _one("CONVERT(varchar(20), MIN(b.AutoID))", _lines(doc))


def _rows(doc: str, _bag: dict[str, str]) -> str:
    return _one("CONVERT(varchar(20), COUNT(*))", _lines(doc))


def _sum(doc: str, _bag: dict[str, str]) -> str:
    return _one(_qty("SUM(b.iQuantity)"), _lines(doc))


def _gone(doc: str, _bag: dict[str, str]) -> str:
    return _one("CONVERT(varchar(20), COUNT(*))", f"FROM dbo.MaterialAppVouch AS h WHERE h.ID = {safe_id(doc)}")


def _mo_link(doc: str, _bag: dict[str, str]) -> str:
    return _one("CONVERT(varchar(20), COUNT(*))", _lines(doc) + " AND ISNULL(b.iMPoIds, 0) <> 0")


def _req(_doc: str, bag: dict[str, str]) -> str:
    # 子件的已申请数量（mom_moallocate.RequisitionQty），子件取挑单的 mo_alloc_line。
    alloc = safe_id(bag.get("mo_alloc_line", ""))
    return _one(_qty("MAX(a.RequisitionQty)"), f"FROM dbo.mom_moallocate AS a WHERE a.AllocateId = {alloc}")


def _iss(_doc: str, bag: dict[str, str]) -> str:
    # 子件的已领数量（mom_moallocate.IssQty）。
    alloc = safe_id(bag.get("mo_alloc_line", ""))
    return _one(_qty("MAX(a.IssQty)"), f"FROM dbo.mom_moallocate AS a WHERE a.AllocateId = {alloc}")


def _out_qty(doc: str, _bag: dict[str, str]) -> str:
    return _one(_qty("SUM(ISNULL(b.fOutQuantity, 0))"), _lines(doc))


def _out_link(doc: str, _bag: dict[str, str]) -> str:
    frm = f"FROM dbo.rdrecords11 AS r WHERE r.ID = {safe_id(doc)} AND ISNULL(r.iMaIDs, 0) <> 0"
    return _one("CONVERT(varchar(20), COUNT(*))", frm)


_READBACK = {
    "ma_line": _line,
    "ma_rows": _rows,
    "ma_qty": _sum,
    "ma_gone": _gone,
    "ma_mo_link": _mo_link,
    "ma_req": _req,
    "ma_iss": _iss,
    "ma_out_qty": _out_qty,
    "ma_out_link": _out_link,
}


def has_ma(name: str) -> bool:
    return name in _READBACK


def ma_sql(name: str, doc_id: str, bag: dict[str, str]) -> str:
    builder = _READBACK.get(name)
    if builder is None:
        raise ValueError("未知 SQL")
    return builder(doc_id, bag)


def ma_samples() -> list[tuple[str, str]]:
    rows = [("matapp-" + name.replace("_", "-"), fn("100", {"mo_alloc_line": "100"})) for name, fn in _READBACK.items()]
    return rows
