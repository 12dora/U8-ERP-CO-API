"""进行中的生产订单修改：已领料、已报检、已入库的已审核订单照样能改。

mo-update-in-progress（可选）：挑账套里一张现有的已审核订单行（有合格入库、有已领料的子件、不是集合订单、不受审批流控制）：
1. 改备注：200，子件和材料出库引用不变；
2. 行数量加 1：200，变动用量子件按比例重算，AllocateId、已领量、替代料、材料出库引用不变；
3. 数量改到合格入库量以下：U8 拒绝 409 u8_rejected，订单不变；
4. 改回原数量和原备注。
mo-update-issued-below-409（可选）：挑一张已审核订单，把数量减到子件需求少于已领量（该存货不能超额领料、选项「检查修改生产
订单数量」打开），同时改备注。U8 在写了订单行和子件之后才拒绝：409 u8_rejected，整张订单的数量、备注、修改人和次数都不变。
子件数量改回后可能差一个最小单位（按比例两次舍入），由快照还原兜底。挑不到订单记 N/A。
步骤 kind 为 "custom"，sql_name 是操作名（MO_PROGRESS_OPS 并入 ops_run）。
"""

from __future__ import annotations

from decimal import ROUND_HALF_UP, Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.made_inv_sql import dec, digits_sql
from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _Run

NAME = "mo-update-in-progress"
BELOW = "mo-update-issued-below-409"
_UPDATE = "/v1/vouchers/update"
_MO = "production_order"
_MEMO = "u8co e2e 进行中订单修改"
_UNIT = Decimal(1)


def _num(expr: str) -> str:
    return f"CONVERT(varchar(40), CONVERT(decimal(28,6), ISNULL({expr}, 0)))"


def pick_sql() -> str:
    """一行：MoId|MoDId|行数量|合格入库量。单行订单，数量不小于 2。"""
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + CONVERT(varchar(20), d.MoId) + N'|' + CONVERT(varchar(20), d.MoDId) + N'|' + "
        + _num("d.Qty") + " + N'|' + " + _num("d.QualifiedInQty") + " AS v\nFROM dbo.mom_orderdetail AS d\n"
        "WHERE d.Status = 3 AND ISNULL(d.IsWFControlled, 0) = 0 AND ISNULL(d.CollectiveFlag, 0) = 0 AND d.Qty >= 2\n"
        "  AND d.QualifiedInQty >= 1 AND NOT EXISTS (SELECT 1 FROM dbo.mom_orderdetail AS o WHERE o.MoId = d.MoId AND o.MoDId <> d.MoDId)\n"
        "  AND EXISTS (SELECT 1 FROM dbo.mom_moallocate AS a WHERE a.MoDId = d.MoDId AND a.IssQty > 0)\n"
        "ORDER BY ISNULL(d.DeclaredQty, 0) DESC, d.MoDId DESC;\n"
    )


def below_pick_sql() -> str:
    """一行：MoId|MoDId|新数量。新数量不低于合格入库量，但按它算出的子件需求少于已领量。"""
    target = "(CEILING(ISNULL(d.QualifiedInQty, 0)) + 1)"
    return (
        "SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + CONVERT(varchar(20), d.MoId) + N'|' + CONVERT(varchar(20), d.MoDId) + N'|' + "
        + _num(target) + " AS v\nFROM dbo.mom_orderdetail AS d JOIN dbo.mom_moallocate AS a ON a.MoDId = d.MoDId\n"
        "JOIN dbo.Inventory AS i ON i.cInvCode = a.InvCode\n"
        f"WHERE d.Status = 3 AND ISNULL(d.IsWFControlled, 0) = 0 AND ISNULL(d.CollectiveFlag, 0) = 0 AND d.Qty > {target}\n"
        "  AND EXISTS (SELECT 1 FROM dbo.AccInformation AS o WHERE o.cSysID = N'MO' AND o.cName = N'bCheckModifyMoQty'"
        " AND o.cValue IN (N'1', N'true'))\n"
        "  AND NOT EXISTS (SELECT 1 FROM dbo.mom_orderdetail AS o WHERE o.MoId = d.MoId AND o.MoDId <> d.MoDId)\n"
        "  AND a.WIPType = 3 AND a.FVFlag = 1 AND ISNULL(i.fOutExcess, 0) = 0 AND ISNULL(i.iDrawBatch, 0) = 0\n"
        f"  AND a.Qty * {target} / d.Qty + 1 < a.IssQty - ISNULL(a.ReplenishQty, 0)\nORDER BY d.MoDId DESC;\n"
    )


def order_sql(line: str) -> str:
    """订单表头和行的校验和（数量、备注、日期、修改人、修改时间和次数）：修改被拒之后应与之前相同。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), BINARY_CHECKSUM(o.ModifyUser, o.ModifyDate, o.ModifyTime, o.UpdCount,"
        " d.Qty, d.AuxQty, d.MrpQty, d.Remark, d.Status, m.StartDate, m.DueDate)) AS v\n"
        "FROM dbo.mom_orderdetail AS d JOIN dbo.mom_order AS o ON o.MoId = d.MoId JOIN dbo.mom_morder AS m ON m.MoDId = d.MoDId"
        f" WHERE d.MoDId = {safe_id(line)};\n"
    )


def memo_sql(line: str) -> str:
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + ISNULL(d.Remark, N'') AS v FROM dbo.mom_orderdetail AS d WHERE d.MoDId = {safe_id(line)};\n"


def comps_sql(line: str) -> str:
    """每个子件一行：AllocateId|FVFlag|数量|件数。"""
    cols = ("CONVERT(varchar(20), a.AllocateId)", "CONVERT(varchar(10), ISNULL(a.FVFlag, 0))", _num("a.Qty"), _num("a.AuxQty"))
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + " + " + N'|' + ".join(cols)
        + f" AS v\nFROM dbo.mom_moallocate AS a WHERE a.MoDId = {safe_id(line)} ORDER BY a.AllocateId;\n"
    )


def links_sql(line: str) -> str:
    """不随数量变的内容：子件（主键、存货、用量、已领量、需求日期）、材料出库引用、替代料三个校验和。"""
    one = safe_id(line)
    alloc = f"JOIN dbo.mom_moallocate AS a ON a.MoDId = {one} AND a.AllocateId ="
    parts = (
        "(SELECT CHECKSUM_AGG(BINARY_CHECKSUM(a.AllocateId, a.SortSeq, a.InvCode, a.BaseQtyN, a.BaseQtyD, a.IssQty, a.WhCode,"
        f" a.StartDemDate, a.EndDemDate)) FROM dbo.mom_moallocate AS a WHERE a.MoDId = {one})",
        "(SELECT CHECKSUM_AGG(BINARY_CHECKSUM(r.AutoID, r.iMPoIds, r.iQuantity))"
        f" FROM dbo.rdrecords11 AS r {alloc} r.iMPoIds)",
        "(SELECT CHECKSUM_AGG(BINARY_CHECKSUM(s.MoallocateSubId, s.AllocateId, s.PartId))"
        f" FROM dbo.mom_moallocatesub AS s {alloc} s.AllocateId)",
    )
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + " + N'|' + ".join(f"CONVERT(varchar(20), ISNULL({p}, 0))" for p in parts) + " AS v;\n"


def _change(run: _Run, mo: int, line: int, **fields: object) -> tuple[int, dict]:
    return run.send(_UPDATE, {"type": _MO, "id": mo, "lines": [dict(fields, op="update", line_id=line)]})


def _saved(run: _Run, mo: int, line: int, what: str, **fields: object) -> None:
    status, payload = _change(run, mo, line, **fields)
    if status != 200 or payload.get("changed") != 1:
        raise _Fail(f"{what}应 200 且 changed=1，实际 {status} {payload.get('code')} {payload.get('message')}"[:200])


def scaled(before: list[str], after: list[str], rate: Decimal, digits: tuple[int, int]) -> list[str]:
    """变动用量子件的数量、件数应为原值 × 比例后舍入，其余不变；返回不符的子件。"""
    bad = []
    for old, new in zip(before, after, strict=True):
        o, n = old.split("|"), new.split("|")
        factor = rate if o[1] == "1" else _UNIT
        want = [(dec(o[2 + k]) * factor).quantize(_UNIT.scaleb(-digits[k]), rounding=ROUND_HALF_UP) if factor != 1 else dec(o[2 + k])
                for k in (0, 1)]
        if o[:2] != n[:2] or [dec(n[2]), dec(n[3])] != want:
            bad.append(f"{old} → {new}")
    return bad


def _flow(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 4)
    if parts is None:
        return "N/A", "账套没有已领料、已入库的单行生产订单"
    mo, line, qty, received = int(parts[0]), int(parts[1]), dec(parts[2]), dec(parts[3])
    memo = run.cell(memo_sql(parts[1]))
    before, links = run.cells(comps_sql(parts[1])), run.cell(links_sql(parts[1]))

    def same(what: str) -> None:
        if run.cell(links_sql(parts[1])) != links:
            raise _Fail(what + "：子件、材料出库引用或替代料变了")

    _saved(run, mo, line, "改备注", remark=_MEMO)
    same("改备注后")
    if run.cells(comps_sql(parts[1])) != before:
        raise _Fail("改备注后子件数量变了")
    _saved(run, mo, line, "数量加 1", qty=float(qty + 1))
    same("数量加 1 后")
    dg, nd = (int(part) for part in run.cell(digits_sql()).split("|"))
    more = run.cells(comps_sql(parts[1]))
    bad = scaled(before, more, (qty + 1) / qty, (dg, nd))
    if bad:
        raise _Fail("子件没有按比例重算：" + "；".join(bad)[:160])
    status, payload = _change(run, mo, line, qty=float((received / 2).quantize(Decimal("0.01"))))
    if (status, payload.get("code")) != (409, "u8_rejected"):
        raise _Fail(f"数量低于合格入库量应 409 u8_rejected，实际 {status} {payload.get('code')}")
    same("被拒后")
    if run.cells(comps_sql(parts[1])) != more:
        raise _Fail("被拒后子件数量变了")
    _saved(run, mo, line, "改回", qty=float(qty), remark=memo)
    same("改回后")
    return "PASS", f"订单行 {line}：子件 {len(before)} 个，改备注、加数量、低于入库量被拒、改回"


def _below(run: _Run) -> tuple[str, str]:
    parts = run.pick(below_pick_sql(), 3)
    if parts is None:
        return "N/A", "账套没有减数量会低于已领量的生产订单，或没打开选项「检查修改生产订单数量」"
    reads = (order_sql(parts[1]), comps_sql(parts[1]), links_sql(parts[1]))
    before = [run.cells(query) for query in reads]
    status, payload = _change(run, int(parts[0]), int(parts[1]), qty=float(dec(parts[2])), remark=_MEMO)
    if (status, payload.get("code")) != (409, "u8_rejected"):
        raise _Fail(f"子件需求少于已领量应 409 u8_rejected，实际 {status} {payload.get('code')} {payload.get('message')}"[:200])
    if [run.cells(query) for query in reads] != before:
        raise _Fail("U8 拒绝后订单有变化，保存没有整体回滚")
    return "PASS", f"订单行 {parts[1]}：数量减到 {parts[2]} 被拒，订单不变"


def mo_issued_below(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _below)


def mo_in_progress(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _flow)


MO_PROGRESS_OPS = {"mo_in_progress": mo_in_progress, "mo_issued_below": mo_issued_below}


def mo_progress_samples() -> list[tuple[str, str]]:
    return [("mo-progress-pick", pick_sql()), ("mo-progress-memo", memo_sql("100")),
            ("mo-progress-comps", comps_sql("100")), ("mo-progress-links", links_sql("100")),
            ("mo-progress-below", below_pick_sql()), ("mo-progress-order", order_sql("100"))]


def _case(name: str, op: str, title: str) -> CaseSpec:
    step = Step("custom", sql_name=op, id_from="none")
    return CaseSpec(name, title, (), (step,), True, optional=True, tags=frozenset(("bom", "w:production_order")), routes=(_UPDATE,))


def mo_progress_cases() -> list[CaseSpec]:
    return [
        _case(NAME, "mo_in_progress",
              "已领料、已入库的生产订单修改：改备注、改数量，子件原行保留、按比例重算；低于入库量 U8 拒绝；改回"),
        _case(BELOW, "mo_issued_below", "已领料生产订单改小数量（子件需求少于已领量）U8 拒绝，订单整体回滚"),
    ]
