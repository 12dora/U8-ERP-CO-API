"""扩展关闭 / 打开用例（close-sales-more / close-purchase-more / close-stock-more）。"""

from __future__ import annotations

from co.e2e.casespec import close_more_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _Run

_CREATE = "/v1/vouchers/create"
_GENERATE = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_CLOSE = "/v1/vouchers/close"


def _expect(ok: bool, msg: str) -> None:
    if not ok:
        raise _Fail(msg)


def _req(kind: str, doc: int, action: str, line_ids: list[int] | None = None, dry: bool = False) -> dict:
    body: dict = {"type": kind, "id": doc, "action": action}
    if line_ids is not None:
        body["line_ids"] = line_ids
    if dry:
        body["dry_run"] = True
    return body


def _deny(run: _Run, body: dict, want_status: int, what: str) -> None:
    status, payload = run.send(_CLOSE, body)
    _expect(status == want_status, f"{what}应 {want_status}，实际 {status} {payload.get('message')}"[:200])


def _two(run: _Run, table: str, fk: str, pk: str, doc: int) -> tuple[int, int]:
    parts = run.pick(q.two_lines_sql(table, fk, pk, doc), 3)
    if parts is None or parts[0] != "2" or parts[1] == parts[2]:
        raise _Fail(f"{table}({doc}) 应有 2 行，实际 {parts}")
    return int(parts[1]), int(parts[2])


def _dry_close(run: _Run, kind: str, doc: int, line_ids: list[int] | None = None) -> None:
    res = run.ok(_CLOSE, _req(kind, doc, "close", line_ids, True), f"{kind} 关闭预演")
    _expect(res.get("dry_run") is True and res.get("mode") == "rollback", f"{kind} 预演模式不符：{res}")


def _cycle_whole(run: _Run, kind: str, doc: int) -> None:
    c = run.ok(_CLOSE, _req(kind, doc, "close"), f"{kind} 整单关闭")
    run.undo.append((_CLOSE, _req(kind, doc, "open"), f"{kind} 打开"))
    _expect(c.get("closed") is True, f"{kind} 整单关闭后 closed 应为 true")
    _deny(run, _req(kind, doc, "close"), 409, f"{kind} 重复关闭")
    o = run.ok(_CLOSE, _req(kind, doc, "open"), f"{kind} 整单打开")
    run.undo.pop()
    _expect(o.get("closed") is False, f"{kind} 整单打开后 closed 应为 false")


def _cycle_row(run: _Run, kind: str, doc: int, line1: int, line2: int) -> None:
    c = run.ok(_CLOSE, _req(kind, doc, "close", [line1]), f"{kind} 按行关闭")
    run.undo.append((_CLOSE, _req(kind, doc, "open", [line1]), f"{kind} 按行打开"))
    by_id = {row["line_id"]: row["closed"] for row in c.get("lines", [])}
    _expect(by_id.get(line1) is True and by_id.get(line2) is False, f"{kind} 按行关闭结果不符：{by_id}")
    _deny(run, _req(kind, doc, "close", [line1]), 409, f"{kind} 重复按行关闭")
    o = run.ok(_CLOSE, _req(kind, doc, "open", [line1]), f"{kind} 按行打开")
    run.undo.pop()
    by_id2 = {row["line_id"]: row["closed"] for row in o.get("lines", [])}
    _expect(by_id2.get(line1) is False and by_id2.get(line2) is False, f"{kind} 按行打开结果不符：{by_id2}")


def _make_dispatch(run: _Run, seed: list[str]) -> tuple[int, int, int]:
    cus, dep, st, wh, i1, i2 = seed
    so = run.made(_CREATE, {
        "type": "sale_order",
        "head": {"ccuscode": cus, "cdepcode": dep, "cstcode": st, "ddate": run.env.today},
        "lines": [
            {"cinvcode": i1, "iquantity": 2, "itaxunitprice": 10, "dpredate": run.env.today},
            {"cinvcode": i2, "iquantity": 2, "itaxunitprice": 20, "dpredate": run.env.today},
        ],
    }, "新建销售订单")
    run.drop("sale_order", so)
    run.ok(_VERIFY, {"type": "sale_order", "id": so, "action": "verify"}, "审核销售订单")
    run.unverify("sale_order", so)
    so1, so2 = _two(run, "SO_SODetails", "ID", "iSOsID", so)
    dl = run.made(_GENERATE, {
        "type": "dispatch",
        "id": so,
        "head": {"cWhCode": wh, "dDate": run.env.today},
        "lines": [
            {"source_line_id": so1, "quantity": 1, "cWhCode": wh},
            {"source_line_id": so2, "quantity": 1, "cWhCode": wh},
        ],
    }, "生单蓝字发货单")
    run.drop("dispatch", dl)
    _deny(run, _req("dispatch", dl, "close"), 409, "未审核发货单关闭")
    run.ok(_VERIFY, {"type": "dispatch", "id": dl, "action": "verify"}, "审核蓝字发货单")
    run.unverify("dispatch", dl)
    dl1, dl2 = _two(run, "DispatchLists", "DLID", "iDLsID", dl)
    return dl, dl1, dl2


def _sales_body(run: _Run) -> tuple[str, str]:
    seed = run.pick(q.SA_SEED_SQL, 6)
    if seed is None:
        return "N/A", "缺少销售基础档案"
    cus, dep, st, wh, i1, i2 = seed
    dl_id, dl1, dl2 = _make_dispatch(run, seed)
    _dry_close(run, "dispatch", dl_id)
    _cycle_row(run, "dispatch", dl_id, dl1, dl2)
    _cycle_whole(run, "dispatch", dl_id)
    left = run.pick(q.dl_closers_left_sql(dl_id), 2)
    _expect(left == ["0", "0"], f"发货单打开后关闭列应全部清空，实际 {left}")

    sr = run.made(_CREATE, {
        "type": "sale_return",
        "head": {"ccuscode": cus, "cdepcode": dep, "cstcode": st, "ddate": run.env.today},
        "lines": [{"cinvcode": i1, "cwhcode": wh, "iquantity": 1, "itaxunitprice": 10},
                  {"cinvcode": i2, "cwhcode": wh, "iquantity": 1, "itaxunitprice": 20}],
    }, "新建退货单")
    run.drop("sale_return", sr)
    _deny(run, _req("sale_return", sr, "close"), 409, "未审核退货单关闭")
    run.ok(_VERIFY, {"type": "sale_return", "id": sr, "action": "verify"}, "审核退货单")
    run.unverify("sale_return", sr)
    sr1, sr2 = _two(run, "DispatchLists", "DLID", "iDLsID", sr)
    _dry_close(run, "sale_return", sr, [sr1])
    _cycle_row(run, "sale_return", sr, sr1, sr2)
    _cycle_whole(run, "sale_return", sr)

    sq = run.made(_CREATE, {
        "type": "sale_quote",
        "head": {"ccuscode": cus, "cdepcode": dep, "cstcode": st, "ddate": run.env.today},
        "lines": [{"cinvcode": i1, "iquantity": 1, "itaxunitprice": 10},
                  {"cinvcode": i2, "iquantity": 1, "itaxunitprice": 20}],
    }, "新建报价单")
    run.drop("sale_quote", sq)
    sq1, _sq2 = _two(run, "SA_QuoDetails", "ID", "AutoID", sq)
    _deny(run, _req("sale_quote", sq, "close", [sq1]), 400, "报价单按行关闭")
    _dry_close(run, "sale_quote", sq)
    _cycle_whole(run, "sale_quote", sq)
    _deny(run, _req("sale_invoice", 1, "close"), 400, "销售发票不支持关闭")
    return "PASS", f"发货单 {dl_id}、退货单 {sr}、报价单 {sq} 关闭与打开通过"


def _purchase_body(run: _Run) -> tuple[str, str]:
    seed = run.pick(q.PU_SEED_SQL, 6)
    if seed is None:
        return "N/A", "缺少采购基础档案"
    ven, dep, pt, wh, i1, i2 = seed
    req = run.made(_CREATE, {
        "type": "purchase_requisition",
        "head": {"cdepcode": dep, "ddate": run.env.today},
        "lines": [{"cinvcode": i1, "fquantity": 2, "drequirdate": run.env.today},
                  {"cinvcode": i2, "fquantity": 2, "drequirdate": run.env.today}],
    }, "新建请购单")
    run.drop("purchase_requisition", req)
    _deny(run, _req("purchase_requisition", req, "close"), 409, "未审核请购单关闭")
    run.ok(_VERIFY, {"type": "purchase_requisition", "id": req, "action": "verify"}, "审核请购单")
    run.unverify("purchase_requisition", req)
    r1, r2 = _two(run, "PU_AppVouchs", "ID", "AutoID", req)
    _dry_close(run, "purchase_requisition", req, [r1])
    _cycle_row(run, "purchase_requisition", req, r1, r2)

    pr = run.made(_CREATE, {
        "type": "purchase_return",
        "head": {"cvencode": ven, "cdepcode": dep, "cptcode": pt, "ddate": run.env.today},
        "lines": [{"cinvcode": i1, "cwhcode": wh, "iquantity": 1, "ioritaxcost": 10},
                  {"cinvcode": i2, "cwhcode": wh, "iquantity": 1, "ioritaxcost": 20}],
    }, "新建采购退货单")
    run.drop("purchase_return", pr)
    _dry_close(run, "purchase_return", pr)
    _cycle_whole(run, "purchase_return", pr)
    run.ok(_VERIFY, {"type": "purchase_return", "id": pr, "action": "verify"}, "审核采购退货单")
    run.unverify("purchase_return", pr)
    p1, p2 = _two(run, "PU_ArrivalVouchs", "ID", "Autoid", pr)
    _cycle_row(run, "purchase_return", pr, p1, p2)
    _deny(run, _req("purchase_invoice", 1, "close"), 400, "采购发票不支持关闭")
    return "PASS", f"请购单 {req} 按行、采购退货单 {pr} 整单与按行关闭打开通过"


def _stock_body(run: _Run) -> tuple[str, str]:
    seed = run.pick(q.ST_SEED_SQL, 6)
    if seed is None:
        return "N/A", "缺少库存基础档案"
    dep, rd, w1, w2, i1, i2 = seed
    ma = run.made(_CREATE, {
        "type": "material_app",
        "head": {"cdepcode": dep, "crdcode": rd, "ddate": run.env.today},
        "lines": [{"cinvcode": i1, "cwhcode": w1, "iquantity": 2},
                  {"cinvcode": i2, "cwhcode": w1, "iquantity": 2}],
    }, "新建领料申请单")
    run.drop("material_app", ma)
    m1, m2 = _two(run, "MaterialAppVouchs", "ID", "AutoID", ma)
    _dry_close(run, "material_app", ma)
    _cycle_whole(run, "material_app", ma)
    _cycle_row(run, "material_app", ma, m1, m2)

    tr = run.made(_CREATE, {
        "type": "transfer_request",
        "head": {"cowhcode": w1, "ciwhcode": w2, "dtvdate": run.env.today},
        "lines": [{"cinvcode": i1, "itvquantity": 2}, {"cinvcode": i2, "itvquantity": 2}],
    }, "新建调拨申请单")
    run.drop("transfer_request", tr)
    t1, _t2 = _two(run, "ST_AppTransVouchs", "ID", "autoID", tr)
    _deny(run, _req("transfer_request", tr, "close", [t1]), 400, "调拨申请单按行关闭")
    _dry_close(run, "transfer_request", tr)
    _cycle_whole(run, "transfer_request", tr)
    _deny(run, _req("purchase_in", 1, "close"), 400, "采购入库不支持关闭")
    _deny(run, _req("sale_out", 1, "close"), 400, "销售出库不支持关闭")
    return "PASS", f"领料申请单 {ma}、调拨申请单 {tr} 关闭与打开通过"


def close_sales_more(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _sales_body)


def close_purchase_more(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _purchase_body)


def close_stock_more(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _stock_body)


CLOSE_MORE_OPS = {
    "close_sales_more": close_sales_more,
    "close_purchase_more": close_purchase_more,
    "close_stock_more": close_stock_more,
}


def close_more_cases() -> list[CaseSpec]:
    routes = (_CREATE, _VERIFY, _CLOSE, "/v1/vouchers/delete")
    sa_routes = (_CREATE, _GENERATE, _VERIFY, _CLOSE, "/v1/vouchers/delete")
    return [
        CaseSpec("close-sales-more", "发货单 / 退货单 / 报价单关闭与打开", (),
                 (Step("custom", sql_name="close_sales_more", id_from="none"),), True, optional=True,
                 tags=frozenset(("w:sale_order", "w:dispatch", "w:sale_return", "w:sale_quote")), routes=sa_routes),
        CaseSpec("close-purchase-more", "请购单按行与采购退货单关闭与打开", (),
                 (Step("custom", sql_name="close_purchase_more", id_from="none"),), True, optional=True,
                 tags=frozenset(("w:purchase_requisition", "w:purchase_return")), routes=routes),
        CaseSpec("close-stock-more", "领料申请单与调拨申请单关闭与打开", (),
                 (Step("custom", sql_name="close_stock_more", id_from="none"),), True, optional=True,
                 tags=frozenset(("w:material_app", "w:transfer_request")), routes=routes),
    ]
