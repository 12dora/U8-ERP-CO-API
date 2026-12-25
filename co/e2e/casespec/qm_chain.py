"""来料、产品检验链：现建「订单 → 到货 → 报检 → 检验（审批通过）」供用例使用，以及参照合并检验的来料检验单生成采购入库。

incoming_lines / check：来料链条的唯一造数入口，每一步记清理动作（_Run.undo），由用例的 _guard 倒序撤回。
with_made_check：qm_reject 各用例挑不到造数的检验单时，现建一张不良数量 1 的普通检验单再跑。
purchase-in-merged-check：两张采购订单各到货 3 个、报检 3 个 → 合并检验并审批通过 → 来源行不是本检验单的合并来源 400、超过来源剩余 409 →
  第一个来源先入 1 个（部分数量）→ 两个来源合成第二张入库单（2 个、3 个），两个来源、检验单都入完 → 再入 409 →
  修改第二张：第一行 2 改 1、删第二行 → 改回超过剩余 409 → 审核、弃审、删除两张入库单，每一步核对合并来源、检验单、到货行、订单行的累计数。
purchase-in-check-made：同样的链条建一张普通检验单，入库、减量、加量、删除，核对累计数。
pick_or_make_checks：产成品入库用例挑不到产品检验单时现建。
挑不到要来料检验的存货、供应商或检验方案，或没有发布检验单审批流时 N/A。
"""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import dataclass, replace
from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.mo_made import made_orders
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.qm_chain_sql import details_sql, levels_sql, receipt_sql, source_sql
from co.e2e.casespec.qm_merge import _fill, _Pick, _refused
from co.e2e.casespec.qm_merge_reject import _approved, _head, arrive, inspected
from co.e2e.casespec.qm_reject import INCOMING, PRODUCT, Flow, Pick, choices
from co.e2e.casespec.qm_merge_reject_sql import check_inv_sql
from co.e2e.casespec.qm_merge_sql import pick_sql
from co.e2e.casespec.qm_wf_cycles import _not_ready
from co.e2e.casespec.qm_write_sql import qmi_def_sql, qmp_def_sql, qmp_src_sql
from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_WF = "/v1/workflow/"
_CHECK = "qm_incoming_check"
_QTY = 3


@dataclass(frozen=True)
class Source:
    """建链条用的档案（qm_chain_sql.source_sql）。"""

    ven: str
    dep: str
    ptype: str
    inv: str
    wh: str
    project: str
    person: str


def source(run: _Run) -> Source:
    parts = run.pick(source_sql(), 7)
    if parts is None:
        raise _NotApplicable("挑不到要来料检验的存货、供应商、仓库和检验方案")
    return Source(*(safe_lot(part) for part in parts))


def order(run: _Run, src: Source, qty: int, cells: dict | None = None) -> tuple[str, str]:
    """新建并审核一张采购订单（cells 覆盖表体字段）；返回订单 ID、行 ID。"""
    head = {"cvencode": src.ven, "cdepcode": src.dep, "cptcode": src.ptype, "dpodate": run.env.today}
    line = {"cinvcode": src.inv, "iquantity": qty, "iunitprice": 10, **(cells or {})}
    payload = run.ok(_CREATE, {"type": "purchase_order", "head": head, "lines": [line]}, "新建采购订单")
    doc = str(safe_id(str(payload["id"])))
    run.drop("purchase_order", int(doc))
    run.ok(_VERIFY, {"type": "purchase_order", "id": int(doc), "action": "verify"}, "审核采购订单")
    run.unverify("purchase_order", int(doc))
    return doc, run.cell(f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), MIN(d.ID)) AS v FROM dbo.PO_Podetails AS d WHERE d.POID = {doc};")


def incoming(run: _Run, src: Source, qty: int) -> tuple[str, int, str]:
    """订单 → 到货 → 报检各 qty 个；返回到货行、报检单 ID、报检行。"""
    fill = _fill(run, 351)
    arrival = arrive(run, [*order(run, src, qty), src.wh], qty)
    return (arrival[1], *inspected(run, "qm_incoming_inspect", arrival, fill, qty))


def _single(run: _Run, flow: Flow, inspect: tuple[int, str], amounts: tuple[int, int], head: dict) -> int:
    """普通检验单：amounts 为（检验数量，其中不良数量），审批通过。"""
    qty, bad = amounts
    line = {"source_line_id": int(inspect[1]), "quantity": qty, "fRegQuantity": qty - bad, "fDisQuantity": bad}
    return approved_check(run, flow, {"id": inspect[0], "head": head, "lines": [line]})


def approved_check(run: _Run, flow: Flow, request: dict) -> int:
    """生成检验单（普通或合并检验）并审批通过。"""
    doc = run.made(_GEN, {"type": flow.source, **request}, "生成检验单")
    run.drop(flow.source, doc)
    _approved(run, flow.source, flow.check_biz, doc)
    return doc


def _two_orders(run: _Run) -> list[str] | None:
    """两条同存货、剩余可报检 >= 6 的生产订单行；挑不到时照一条要检验的订单行新建两张。"""
    orders = run.pick(pick_sql(6), 6)
    like = run.pick(qmp_src_sql(), 4) if orders is None else None
    if like is None:
        return orders
    made_orders(run, like[1])
    return run.pick(pick_sql(6), 6)


def pick_or_make_checks(run: _Run, query: str, count: int, merged: bool) -> list[str] | None:
    """按 query 挑产品检验单；挑不到时参照两条生产订单行各报检 4 个，现建两张合格的检验单（或一张合并检验单）再挑一次。"""
    parts = run.pick(query, count)
    if parts is not None or _not_ready(run.env, run.spec, PRODUCT.check_biz):
        return parts
    orders = _two_orders(run)
    if orders is None:
        return None
    pick = _Pick(orders)
    head, fill = _head(run, pick.project, pick.person, 354, qmp_def_sql()), _fill(run, 352)
    rows = [inspected(run, "qm_product_inspect", line, fill, 4)
            for line in ((pick.mo_a, pick.line_a), (pick.mo_b, pick.line_b))]
    if merged:
        approved_check(run, PRODUCT, {"source_ids": [int(row[1]) for row in rows], "head": head})
    else:
        for row in rows:
            _single(run, PRODUCT, row, (4, 0), head)
    return run.pick(query, count)


def _made_product(run: _Run, flow: Flow) -> int:
    parts = run.pick(qmp_src_sql(), 4)
    if parts is None:
        raise _NotApplicable("挑不到要检验、剩余可报检不少于 2 的已审核生产订单行")
    head = _head(run, safe_lot(parts[2]), safe_lot(parts[3]), 354, qmp_def_sql())
    made = inspected(run, "qm_product_inspect", (safe_id(parts[0]), safe_id(parts[1])), _fill(run, 352), 2)
    return _single(run, flow, made, (2, 1), head)


def _made_incoming(run: _Run, flow: Flow) -> int:
    src = source(run)
    head = _head(run, src.project, src.person, 353, qmi_def_sql())
    return _single(run, flow, incoming(run, src, 2)[1:], (2, 1), head)


def with_made_check(env: Env, spec: CaseSpec, flow: Flow, body: Callable[[Pick], tuple[str, str]]) -> tuple[str, str]:
    def run_body(run: _Run) -> tuple[str, str]:
        base, why = choices(env, spec, flow)
        why = why or _not_ready(env, spec, flow.check_biz)
        if base is None or why:
            return "N/A", why
        check = _made_incoming(run, flow) if flow.source == INCOMING.source else _made_product(run, flow)
        return body(replace(base, check=check, qty=1, inv=safe_lot(run.cell(check_inv_sql(str(check))))))

    return _guard(env, spec, run_body)


# ---- 参照合并检验的来料检验单入库 ----


class _Merged:
    """一张合并检验单和它的两个来源。"""

    def __init__(self, run: _Run, check: int, arrivals: list[str], wh: str) -> None:
        self.run, self.check, self.arrivals, self.wh = run, check, arrivals, wh
        rows = [row.split("|") for row in run.cells(details_sql(str(check)))]
        self.lines = [int(next(row[0] for row in rows if row[1] == line)) for line in arrivals]

    def body(self, *parts: tuple[int, float]) -> dict:
        lines = [{"source_line_id": line, "quantity": qty} for line, qty in parts]
        head = {"cwhcode": self.wh, "ddate": self.run.env.today, "cmemo": "DEMO-001"}
        return {"type": "purchase_in", "source_type": _CHECK, "id": self.check, "head": head, "lines": lines}

    def made(self, *parts: tuple[int, float]) -> int:
        doc = self.run.made(_GEN, self.body(*parts), "参照合并检验的来料检验单生成采购入库")
        self.run.drop("purchase_in", doc)
        return doc

    def want(self, when: str, *sums: int) -> None:
        """两个来源的累计入库应为 sums；检验单是合计，到货行、订单行同各自来源，入完才有完毕标记。"""
        rows = {row.split("|")[0]: row.split("|")[2:] for row in self.run.cells(details_sql(str(self.check)))}
        got = [(Decimal(rows[str(line)][0]), rows[str(line)][1]) for line in self.lines]
        want = [(Decimal(qty), str(int(qty == _QTY))) for qty in sums]
        if got != want:
            raise _Fail(f"{when}合并来源（累计入库、完毕标记）应为 {want}，实际 {got}")
        cells = self.run.cell(levels_sql(str(self.check), self.arrivals)).split("|")
        levels = [Decimal(cells[0]), *(Decimal(cell) for cell in cells[2:])]
        full = [Decimal(sum(sums)), *(Decimal(qty) for qty in sums for _ in range(2))]
        if levels != full:
            raise _Fail(f"{when}检验单 / 到货行 / 订单行累计应为 {full}，实际 {levels}"[:240])


def _rows(run: _Run, doc: int) -> list[list[str]]:
    return [row.split("|") for row in run.cells(receipt_sql(str(doc)))]


def _want_rows(run: _Run, doc: int, merged: _Merged, *want: tuple[int, int]) -> list[int]:
    """入库行的合并来源、检验单、到货行、订单行、数量；返回行 ID。"""
    rows = _rows(run, doc)
    full = [[str(merged.lines[at]), str(merged.check), merged.arrivals[at], "1", f"{qty}.0000"] for at, qty in want]
    if [row[1:] for row in rows] != full:
        raise _Fail(f"入库单 {doc} 的行应为 {full}，实际 {[row[1:] for row in rows]}"[:240])
    return [int(row[0]) for row in rows]


def _edit(run: _Run, merged: _Merged, doc: int) -> None:
    first, second = _want_rows(run, doc, merged, (0, 2), (1, _QTY))
    rows = [{"op": "update", "line_id": first, "iquantity": 1}, {"op": "delete", "line_id": second}]
    run.ok(_UPDATE, {"type": "purchase_in", "id": doc, "lines": rows}, "修改采购入库：改数量、删行")
    _want_rows(run, doc, merged, (0, 1))
    merged.want("修改后", 2, 0)
    status, payload = run.send(_UPDATE, {"type": "purchase_in", "id": doc,
                                         "lines": [{"op": "update", "line_id": first, "iquantity": _QTY}]})
    if status != 409 or payload.get("code") != "state_mismatch":
        raise _Fail(f"改到超过来源剩余应 409 state_mismatch，实际 {status} {payload.get('message')}"[:240])


def _merged_in_body(run: _Run) -> tuple[str, str]:
    why = _not_ready(run.env, run.spec, INCOMING.check_biz)
    if why:
        return "N/A", why
    src = source(run)
    head = _head(run, src.project, src.person, 353, qmi_def_sql())
    parts = [incoming(run, src, _QTY) for _ in range(2)]
    check = approved_check(run, INCOMING, {"source_ids": [int(part[2]) for part in parts], "head": head})
    merged = _Merged(run, check, [part[0] for part in parts], src.wh)
    one, two = merged.lines
    _refused(run, merged.body((max(merged.lines) + 1, 1)), 400, "来源行不是本检验单的合并来源")
    _refused(run, merged.body((one, _QTY + 1)), 409, "超过来源剩余数量")
    first = merged.made((one, 1))
    _want_rows(run, first, merged, (0, 1))
    merged.want("第一张入库后", 1, 0)
    second = merged.made((one, 2), (two, _QTY))
    merged.want("第二张入库后", _QTY, _QTY)
    _refused(run, merged.body((one, 1)), 409, "已入库完毕的来源再入库")
    _edit(run, merged, second)
    run.ok(_VERIFY, {"type": "purchase_in", "id": second, "action": "verify"}, "审核采购入库")
    run.unverify("purchase_in", second)
    run.settle(2)
    merged.want("删除第二张后", 1, 0)
    run.settle(1)
    merged.want("全部删除后", 0, 0)
    return "PASS", f"合并检验单 {check} → 采购入库 {first}、{second}：部分、多行、修改、删行、删除，四处累计数一致"


def _plain_levels(run: _Run, check: int, arrival: str, want: int, when: str) -> None:
    cells = run.cell(levels_sql(str(check), [arrival])).split("|")
    got = [Decimal(cells[at]) for at in (0, 2, 3)]
    if got != [Decimal(want)] * 3:
        raise _Fail(f"{when}检验单 / 到货行 / 订单行累计应都是 {want}，实际 {got}")


def _plain_in_body(run: _Run) -> tuple[str, str]:
    why = _not_ready(run.env, run.spec, INCOMING.check_biz)
    if why:
        return "N/A", why
    src = source(run)
    head = _head(run, src.project, src.person, 353, qmi_def_sql())
    arrival, *inspect = incoming(run, src, _QTY)
    check = _single(run, INCOMING, (inspect[0], inspect[1]), (_QTY, 0), head)
    lines = [{"source_line_id": check, "quantity": 2}]
    request = {"type": "purchase_in", "source_type": _CHECK, "id": check, "head": {"cwhcode": src.wh}, "lines": lines}
    _refused(run, {**request, "lines": [*lines, {"source_line_id": check + 1, "quantity": 1}]}, 400, "普通检验单给两行")
    doc = run.made(_GEN, request, "参照来料检验单生成采购入库")
    run.drop("purchase_in", doc)
    _plain_levels(run, check, arrival, 2, "生成后")
    line = int(_rows(run, doc)[0][0])
    for qty in (1, _QTY):
        edit = {"type": "purchase_in", "id": doc, "lines": [{"op": "update", "line_id": line, "iquantity": qty}]}
        run.ok(_UPDATE, edit, "修改采购入库数量")
        _plain_levels(run, check, arrival, qty, "修改后")
    run.settle(1)
    _plain_levels(run, check, arrival, 0, "删除后")
    return "PASS", f"检验单 {check} → 采购入库 {doc}：部分数量、减量、加量、删除，三处累计数一致"


def purchase_in_plain_check(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _plain_in_body)


def purchase_in_merged_check(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _merged_in_body)


QM_CHAIN_OPS = {"purchase_in_merged_check": purchase_in_merged_check, "purchase_in_plain_check": purchase_in_plain_check}


def qm_chain_cases() -> list[CaseSpec]:
    routes = (_CREATE, _GEN, _UPDATE, _VERIFY, _DELETE, *(_WF + act for act in ("submit", "approve", "abandon", "withdraw")))
    kinds = ("purchase_order", "arrival", "qm_incoming_inspect", "qm_incoming_check", "purchase_in")
    tags = frozenset(("stock", "wf", "w:purchase_in", *("new:" + kind for kind in kinds)))
    rows = (
        ("purchase-in-merged-check", "purchase_in_merged_check",
         "合并检验的来料检验单按来源生成采购入库：部分数量、多行、多张、修改、删行、删除，累计数逐步核对"),
        ("purchase-in-check-made", "purchase_in_plain_check",
         "自建来料检验单生成采购入库：部分数量、减量、加量、删除，检验单、到货行、订单行累计数逐步核对"),
    )
    return [CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=tags, routes=routes)
            for name, op, title in rows]
