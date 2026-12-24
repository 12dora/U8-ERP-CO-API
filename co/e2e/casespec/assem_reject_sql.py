"""组装单、拆卸单、到货拒收单（assem_reject）的挑单与回读 SQL。

AR_PACKS 进挑单，has_ar / ar_sql 进 stash / pred 的回读，ar_samples() 进样例 SQL（接线在 wiring 汇总模块）。
标识符都是常量，id 只接受正整数再拼进 SQL；挑出的编码只进请求正文，不拼进 SQL。
组装、拆卸的挑单同形态转换单（同一仓库两种有现存量的简单存货和一个末级部门）；到货拒收单的来源由用例自己建
（无来源蓝字到货单，账套 PU.bPTHavePO 打开时挑不出，用例记 N/A）。
"""

from __future__ import annotations

from co.e2e.account_values import HOME_SQL
from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.stock_other_docs_sql import sm_av_sql

_SAFE = "NOT LIKE N'%[^0-9A-Za-z._-]%'"
MEMO_UPD = "CO桥回归改"


def _code(col: str) -> str:
    return f"LTRIM(RTRIM({col})) {_SAFE} AND LEN(LTRIM(RTRIM({col}))) BETWEEN 1 AND 12"


# ---- 挑单 ----


def arj_sql() -> str:
    # 无来源到货单的主数据：本币供应商、外购免检的简单存货、不管货位的仓库、末级部门、采购类型（优先默认）。
    # 只在 PU.bPTHavePO（普通业务必有订单）不为真时挑。供应商|存货|仓库|部门|采购类型。
    no_free = " AND ".join(f"ISNULL(i.bFree{n}, 0) = 0" for n in range(1, 11))
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(v.cVenCode)) + N'|' + LTRIM(RTRIM(i.cInvCode)) + N'|' + LTRIM(RTRIM(w.cWhCode))
  + N'|' + LTRIM(RTRIM(p.cDepCode)) + N'|' + LTRIM(RTRIM(t.cPTCode)) AS v
FROM dbo.Vendor AS v
CROSS APPLY (
  SELECT TOP (1) i.cInvCode FROM dbo.Inventory AS i
  WHERE ISNULL(i.bPurchase, 0) = 1 AND ISNULL(i.bPropertyCheck, 0) = 0 AND ISNULL(i.iGroupType, 0) = 0
    AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0
    AND i.dEDate IS NULL AND {no_free} AND {_code("i.cInvCode")}
  ORDER BY i.cInvCode
) AS i
CROSS APPLY (
  SELECT TOP (1) w.cWhCode FROM dbo.Warehouse AS w
  WHERE ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bFreeze, 0) = 0 AND {_code("w.cWhCode")}
  ORDER BY w.cWhCode
) AS w
CROSS APPLY (
  SELECT TOP (1) p.cDepCode FROM dbo.Department AS p
  WHERE p.bDepEnd = 1 AND p.dDepEndDate IS NULL AND {_code("p.cDepCode")}
  ORDER BY p.cDepCode
) AS p
CROSS APPLY (
  SELECT TOP (1) t.cPTCode FROM dbo.PurchaseType AS t WHERE {_code("t.cPTCode")}
  ORDER BY ISNULL(t.bDefault, 0) DESC, t.cPTCode
) AS t
WHERE ISNULL(v.cVenExch_name, {HOME_SQL}) = {HOME_SQL} AND v.dEndDate IS NULL AND {_code("v.cVenCode")}
  AND NOT EXISTS (
    SELECT 1 FROM dbo.AccInformation AS a
    WHERE a.cSysID = N'PU' AND a.cName = N'bPTHavePO' AND UPPER(LTRIM(RTRIM(ISNULL(a.cValue, N'')))) IN (N'TRUE', N'1')
  )
ORDER BY v.cVenCode;
"""


# 挑单登记：前导键、按 | 拆开的键、是否必须是正整数 id、SQL。
AR_PACKS = (
    ("asm_wh", ("asm_wh", "asm_a", "asm_b", "asm_dep"), (False, False, False, False), sm_av_sql),
    ("arj_ven", ("arj_ven", "arj_inv", "arj_wh", "arj_dep", "arj_pt"), (False,) * 5, arj_sql),
)


# ---- 回读 ----


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _count(table: str, col: str, doc: str) -> str:
    return _one("CONVERT(varchar(20), COUNT(*))", f"FROM dbo.{table} AS t WHERE t.{col} = {safe_id(doc)}")


def _asm_rows(doc: str, _bag: dict[str, str]) -> str:
    return _count("AssemVouchs", "ID", doc)


def _asm_kit(doc: str, _bag: dict[str, str]) -> str:
    # 表头配套件等于唯一一行套件的存货：1 表示对齐。
    frm = (
        "FROM dbo.AssemVouch AS h JOIN dbo.AssemVouchs AS t ON t.ID = h.ID AND t.bAVType = N'套件' "
        f"AND t.cInvCode = h.cAccPCode WHERE h.ID = {safe_id(doc)}"
    )
    return _one("CONVERT(varchar(20), COUNT(*))", frm)


def _asm_line(doc: str, _bag: dict[str, str]) -> str:
    frm = f"FROM dbo.AssemVouchs AS t WHERE t.ID = {safe_id(doc)} AND t.bAVType = N'散件'"
    return _one("CONVERT(varchar(20), MIN(t.autoID))", frm)


def _asm_added(doc: str, _bag: dict[str, str]) -> str:
    # op add 新增的散件行：散件行里 autoID 最大的那行。
    frm = f"FROM dbo.AssemVouchs AS t WHERE t.ID = {safe_id(doc)} AND t.bAVType = N'散件'"
    return _one("CONVERT(varchar(20), MAX(t.autoID))", frm)


def _asm_kitline(doc: str, _bag: dict[str, str]) -> str:
    frm = f"FROM dbo.AssemVouchs AS t WHERE t.ID = {safe_id(doc)} AND t.bAVType = N'套件'"
    return _one("CONVERT(varchar(20), MIN(t.autoID))", frm)


def _asm_memo(doc: str, _bag: dict[str, str]) -> str:
    frm = (
        "FROM dbo.AssemVouch AS h JOIN dbo.AssemVouchs AS t ON t.ID = h.ID "
        f"WHERE h.ID = {safe_id(doc)} AND h.cAVMemo = N'{MEMO_UPD}' AND t.cbMemo = N'{MEMO_UPD}'"
    )
    return _one("CONVERT(varchar(20), COUNT(*))", frm)


def _kids(doc: str, vouch: str, source: str) -> str:
    # 审核生成的其他出入库单：表头 cBusCode = 单号、cSource = 组装 / 拆卸。
    code = f"(SELECT h.cAVCode FROM dbo.AssemVouch AS h WHERE h.ID = {safe_id(doc)} AND h.cVouchType = N'{vouch}')"
    part = "(SELECT COUNT(*) FROM dbo.{t} AS r WHERE r.cSource = N'" + source + "' AND r.cBusCode = " + code + ")"
    expr = "CONVERT(varchar(20), " + part.format(t="RdRecord08") + " + " + part.format(t="RdRecord09") + ")"
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v;\n"


def _asm_kids(doc: str, _bag: dict[str, str]) -> str:
    return _kids(doc, "13", "组装")


def _dis_kids(doc: str, _bag: dict[str, str]) -> str:
    return _kids(doc, "14", "拆卸")


def _asm_gone(doc: str, _bag: dict[str, str]) -> str:
    return _count("AssemVouch", "ID", doc)


def _arj_line(doc: str, _bag: dict[str, str]) -> str:
    return _one("CONVERT(varchar(20), MIN(t.Autoid))", f"FROM dbo.PU_ArrivalVouchs AS t WHERE t.ID = {safe_id(doc)}")


def _arj_refuse(doc: str, _bag: dict[str, str]) -> str:
    # 来源到货单（本用例一行）的累计拒收数量。
    expr = "CONVERT(varchar(40), CONVERT(decimal(18,4), ISNULL(SUM(t.fRefuseQuantity), 0)))"
    return _one(expr, f"FROM dbo.PU_ArrivalVouchs AS t WHERE t.ID = {safe_id(doc)}")


def _arj_red(doc: str, _bag: dict[str, str]) -> str:
    # 拒收单：iBillType|bNegative|数量合计|挂原行的行数。
    expr = (
        "CONVERT(varchar(5), MAX(ISNULL(h.iBillType, 0))) + N'|' + CONVERT(varchar(5), MAX(CONVERT(int, ISNULL(h.bNegative, 0))))"
        " + N'|' + CONVERT(varchar(40), CONVERT(decimal(18,4), SUM(t.iQuantity)))"
        " + N'|' + CONVERT(varchar(20), SUM(CASE WHEN ISNULL(t.iCorId, 0) <> 0 THEN 1 ELSE 0 END))"
    )
    frm = f"FROM dbo.PU_ArrivalVouch AS h JOIN dbo.PU_ArrivalVouchs AS t ON t.ID = h.ID WHERE h.ID = {safe_id(doc)}"
    return _one(expr, frm)


_READBACK = {
    "asm_rows": _asm_rows,
    "asm_kit": _asm_kit,
    "asm_line": _asm_line,
    "asm_added": _asm_added,
    "asm_kitline": _asm_kitline,
    "asm_memo": _asm_memo,
    "asm_kids": _asm_kids,
    "dis_kids": _dis_kids,
    "asm_gone": _asm_gone,
    "arj_line": _arj_line,
    "arj_refuse": _arj_refuse,
    "arj_red": _arj_red,
}


def has_ar(name: str) -> bool:
    return name in _READBACK


def ar_sql(name: str, doc_id: str, bag: dict[str, str]) -> str:
    builder = _READBACK.get(name)
    if builder is None:
        raise ValueError("未知 SQL")
    return builder(doc_id, bag)


def ar_samples() -> list[tuple[str, str]]:
    rows = [("sdoc-" + lead.replace("_", "-"), sql()) for lead, _names, _flags, sql in AR_PACKS]
    rows.extend(("sdoc-" + name.replace("_", "-"), fn("100", {})) for name, fn in _READBACK.items())
    return rows
