"""盘点单修改（stock_check update）回归用例（stock_check_update）。

stock-check-update：新建盘点单 → 改实盘数量核对 iAdIn/iAdOut=实盘-账面 → 新增行补账面 → 删除行 → 换仓库拒绝 409 → 删除盘点单。
stock-check-update-dry：预演修改 → rollback，原值不变。
stock-check-update-verified-409：已审核盘点单修改 → 409「单据已审核」。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run

_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_DELETE = "/v1/vouchers/delete"
_MEMO = "CO桥盘点修改回归"


def check_pick_sql() -> str:
    """挑一个没有未审核盘点单的非货位仓库、入库/出库收发类别、两个普通存货及第二个仓库。"""
    return """SET NOCOUNT ON;
SELECT TOP (1)
  N'ROW:' + LTRIM(RTRIM(w1.cWhCode)) + N'|' + LTRIM(RTRIM(ISNULL(w2.cWhCode, N'')))
  + N'|' + LTRIM(RTRIM(ri.cRdCode)) + N'|' + LTRIM(RTRIM(ro.cRdCode))
  + N'|' + LTRIM(RTRIM(i1.cInvCode)) + N'|' + LTRIM(RTRIM(i2.cInvCode)) AS v
FROM dbo.Warehouse AS w1
OUTER APPLY (SELECT TOP (1) cWhCode FROM dbo.Warehouse WHERE cWhCode <> w1.cWhCode AND ISNULL(bFreeze, 0) = 0 ORDER BY cWhCode) AS w2
CROSS JOIN (SELECT TOP (1) cRdCode FROM dbo.Rd_Style WHERE bRdFlag = 1 AND bRdEnd = 1 ORDER BY cRdCode) AS ri
CROSS JOIN (SELECT TOP (1) cRdCode FROM dbo.Rd_Style WHERE bRdFlag = 0 AND bRdEnd = 1 ORDER BY cRdCode) AS ro
CROSS JOIN (SELECT TOP (1) cInvCode FROM dbo.Inventory WHERE ISNULL(bInvBatch, 0) = 0 AND ISNULL(bInvQuality, 0) = 0 AND ISNULL(iGroupType, 0) = 0 ORDER BY cInvCode) AS i1
CROSS JOIN (SELECT TOP (1) cInvCode FROM dbo.Inventory WHERE ISNULL(bInvBatch, 0) = 0 AND ISNULL(bInvQuality, 0) = 0 AND ISNULL(iGroupType, 0) = 0 AND cInvCode > (SELECT MIN(cInvCode) FROM dbo.Inventory WHERE ISNULL(bInvBatch, 0) = 0 AND ISNULL(bInvQuality, 0) = 0 AND ISNULL(iGroupType, 0) = 0) ORDER BY cInvCode) AS i2
WHERE ISNULL(w1.bWhPos, 0) = 0 AND ISNULL(w1.bFreeze, 0) = 0
  AND NOT EXISTS (SELECT 1 FROM dbo.CheckVouch AS c WHERE c.cWhCode = w1.cWhCode AND ISNULL(LTRIM(RTRIM(c.cAccounter)), N'') = N'')
ORDER BY w1.cWhCode;
"""


def check_rows_sql(doc_id: int) -> str:
    return (
        f"SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(20), AutoID) + N'|' + LTRIM(RTRIM(cInvCode)) + N'|'"
        f" + CONVERT(varchar(40), ISNULL(iCVQuantity, 0)) + N'|' + CONVERT(varchar(40), ISNULL(iCVCQuantity, 0)) + N'|'"
        f" + CONVERT(varchar(40), ISNULL(iAdInQuantity, 0)) + N'|' + CONVERT(varchar(40), ISNULL(iAdOutQuantity, 0)) AS v"
        f" FROM dbo.CheckVouchs WHERE ID = {int(doc_id)} ORDER BY AutoID;"
    )


def check_verified_sql() -> str:
    return (
        "SET NOCOUNT ON; SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), ID) AS v"
        " FROM dbo.CheckVouch WHERE ISNULL(LTRIM(RTRIM(cAccounter)), N'') <> N'' ORDER BY ID DESC;"
    )


def stock_check_update_samples() -> list[tuple[str, str]]:
    return [
        ("check_upd_pick", check_pick_sql()),
        ("check_upd_rows", check_rows_sql(1)),
        ("check_upd_verified", check_verified_sql()),
    ]


def _rows(run: _Run, doc: int) -> list[tuple[int, str, Decimal, Decimal, Decimal, Decimal]]:
    out = []
    for cell in run.cells(check_rows_sql(doc)):
        p = cell.split("|")
        out.append((int(p[0]), p[1], _dec(p[2]), _dec(p[3]), _dec(p[4]), _dec(p[5])))
    return out


def _make_check(run: _Run, wh: str, ri: str, ro: str, inv: str) -> int:
    head = {"dcvdate": run.env.today, "cwhcode": wh, "cirdcode": ri, "cordcode": ro, "ccvmemo": _MEMO}
    doc = run.made(_CREATE, {"type": "stock_check", "head": head, "lines": [{"cinvcode": inv, "icvcquantity": 10}]}, "新建盘点单")
    run.drop("stock_check", doc)
    return doc


def _check_update(run: _Run) -> tuple[str, str]:
    parts = run.pick(check_pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("挑不到没有未审核盘点单的仓库或普通存货")
    wh1, wh2, ri, ro, inv1, inv2 = parts
    doc = _make_check(run, wh1, ri, ro, inv1)
    r0 = _rows(run, doc)
    if len(r0) != 1:
        raise _Fail(f"新建盘点单应为 1 行，实际 {len(r0)}")
    lid, _inv, book, _act, _in, _out = r0[0]
    new_act = book + Decimal("7")
    run.ok(_UPDATE, {"type": "stock_check", "id": doc, "lines": [{"op": "update", "line_id": lid, "icvcquantity": float(new_act)}]}, "改实盘数量")
    r1 = _rows(run, doc)[0]
    if r1[4] - r1[5] != new_act - book or r1[4] != Decimal("7") or r1[5] != Decimal("0"):
        raise _Fail(f"改实盘后盘盈盘亏不符：{r1}")
    run.ok(_UPDATE, {"type": "stock_check", "id": doc, "lines": [{"op": "add", "cinvcode": inv2, "icvcquantity": 5}]}, "新增盘点行")
    r2 = _rows(run, doc)
    if len(r2) != 2 or r2[1][4] - r2[1][5] != r2[1][3] - r2[1][2]:
        raise _Fail(f"新增行后盘盈盘亏或行数不符：{r2}")
    run.ok(_UPDATE, {"type": "stock_check", "id": doc, "lines": [{"op": "delete", "line_id": r2[1][0]}]}, "删除盘点行")
    if len(_rows(run, doc)) != 1:
        raise _Fail("删行后应剩 1 行")
    if wh2:
        st, pl = run.send(_UPDATE, {"type": "stock_check", "id": doc, "head": {"cwhcode": wh2}})
        if st != 409 or "更换仓库" not in str(pl.get("message") or ""):
            raise _Fail(f"换仓库应 409，实际 {st} {pl.get('message')}")
    run.settle(1)
    return "PASS", f"盘点单({doc}) 改实盘重算盘盈盘亏、增删行、换仓 409 全部通过"


def _check_dry(run: _Run) -> tuple[str, str]:
    parts = run.pick(check_pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("挑不到没有未审核盘点单的仓库或普通存货")
    wh1, _wh2, ri, ro, inv1, _inv2 = parts
    doc = _make_check(run, wh1, ri, ro, inv1)
    before = _rows(run, doc)[0]
    res = run.ok(_UPDATE, {"type": "stock_check", "id": doc, "lines": [{"op": "update", "line_id": before[0], "icvcquantity": float(before[3] + 5)}], "dry_run": True}, "预演修改盘点单")
    if res.get("mode") != "rollback" or _rows(run, doc)[0] != before:
        raise _Fail("盘点单预演修改后数据有变化")
    run.settle(1)
    return "PASS", f"盘点单({doc}) 预演修改 rollback，数据未变"


def _check_verified_409(run: _Run) -> tuple[str, str]:
    raw = run.cell(check_verified_sql())
    if not raw.isdigit():
        raise _NotApplicable("账套没有已审核盘点单")
    doc = int(raw)
    st, pl = run.send(_UPDATE, {"type": "stock_check", "id": doc, "head": {"ccvmemo": "不应改"}})
    if st != 409 or "已审核" not in str(pl.get("message") or ""):
        raise _Fail(f"已审核盘点单应 409「单据已审核」，实际 {st} {pl.get('message')}")
    return "PASS", f"已审核盘点单({doc}) 拒绝 409：{pl.get('message')}"


def _op(fn):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, fn)

    return run_op


STOCK_CHECK_UPDATE_OPS = {
    "stock_check_update": _op(_check_update),
    "stock_check_update_dry": _op(_check_dry),
    "stock_check_update_verified_409": _op(_check_verified_409),
}


def stock_check_update_cases() -> list[CaseSpec]:
    tags = frozenset(("new:stock_check", "w:stock_check", "stock"))
    return [
        CaseSpec("stock-check-update", "盘点单修改：改实盘重算盘盈盘亏、增删行、换仓 409", (),
                 (Step("custom", sql_name="stock_check_update", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-check-update-dry", "盘点单修改预演 rollback，原值不变", (),
                 (Step("custom", sql_name="stock_check_update_dry", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-check-update-verified-409", "已审核盘点单修改拒绝 409", (),
                 (Step("custom", sql_name="stock_check_update_verified_409", id_from="none"),), True, tags=tags, routes=(_UPDATE,)),
    ]
