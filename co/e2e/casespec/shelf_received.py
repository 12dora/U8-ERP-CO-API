"""保质期存货生成采购入库时的批次日期（并在 shelf-po-add-made）。

到货单、采购订单没有批号和日期时由请求给出。参照来料检验单、来料不良品处理单：到货行有的照抄到货行，没有的由请求给，
保质期和单位仍缺时取存货档案。
"""

from __future__ import annotations

from collections.abc import Iterator
from contextlib import contextmanager
from dataclasses import replace

from co.e2e.account_values import home_currency, tax_rate
from co.e2e.casespec import shelf_docs
from co.e2e.casespec.made_inv import Made
from co.e2e.casespec.made_inv_sql import inv_flags_sql
from co.e2e.casespec.pu_aux import _gen
from co.e2e.casespec.pu_settle_manual_sql import arrival_line_sql
from co.e2e.casespec.qm_chain import Source, _single, order, source
from co.e2e.casespec.qm_merge import _fill
from co.e2e.casespec.qm_merge_reject import _approved, _head, inspected
from co.e2e.casespec.qm_reject import INCOMING, body, choices
from co.e2e.casespec.qm_reject_sql import reject_line_sql
from co.e2e.casespec.qm_wf_cycles import _not_ready
from co.e2e.casespec.qm_write_sql import qmi_def_sql
from co.e2e.casespec.shelf_out_sql import arrival_dates_sql, line_rows_sql
from co.e2e.casespec.shelf_stock import CREATE, LOT, LOT2, MEMO, SHELF_DAYS, span, verify
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import po_line_sql


def _ordered(run: _Run, base: shelf_docs._Po) -> tuple[int, int]:
    """已审核的采购订单（保质期存货 4 件）及其行。"""
    head = {"cvencode": base.ven, "cdepcode": base.dep, "cptcode": base.ptype, "dpodate": run.env.today, "cmemo": MEMO,
            "cexch_name": home_currency(run.env.bag), "nflat": 1}
    lines = [{"cinvcode": base.item.inv, "iquantity": 4, "iunitprice": 10, "ipertaxrate": tax_rate(run.env.bag)}]
    po = run.made(CREATE, {"type": "purchase_order", "head": head, "lines": lines}, "新建采购订单")
    run.drop("purchase_order", po)
    verify(run, "purchase_order", po)
    return po, int(run.cell(po_line_sql(str(po))))


def _received_line(run: _Run, base: shelf_docs._Po, doc: int, what: str, lot: tuple[str, str, str] | None = None) -> None:
    """入库行的批号、日期（缺省是备料那组），保质期和单位同存货档案。"""
    item = base.item
    rows = [row.split("|")[:5] for row in run.cells(line_rows_sql("purchase_in", doc, item.inv))]
    want = [*(lot or (LOT, item.made, item.valid)), str(SHELF_DAYS["imassdate"]), "3"]
    if rows != [want]:
        raise _Fail(f"{what}：入库行应为 {want}，实际 {rows}"[:240])


def received(run: _Run, made: Made) -> str:
    """到货单、采购订单没有批号和日期时，生成采购入库由请求给出。"""
    base = shelf_docs._Po(run, made)
    item = base.item
    lot = {"cbatch": LOT, "dmadedate": item.made, "dvdate": item.valid}
    po, po_line = _ordered(run, base)
    arr = _gen(run, "arrival", ("purchase_order", po, po_line), 4, base.wh)
    verify(run, "arrival", arr)
    stored = _gen(run, "purchase_in", ("arrival", arr, int(run.cell(arrival_line_sql(arr)))), 4, base.wh, **lot)
    _received_line(run, base, stored, "参照到货单")
    verify(run, "purchase_in", stored)
    run.settle(1)
    po, po_line = _ordered(run, base)
    direct = _gen(run, "purchase_in", ("purchase_order", po, po_line), 4, base.wh, **lot)
    _received_line(run, base, direct, "参照采购订单")
    verify(run, "purchase_in", direct)
    run.settle(1)
    return f"到货单、采购订单生成入库 {stored}、{direct} 由请求给批号和日期；" + _inspected(run, base)


@contextmanager
def _to_inspect(run: _Run, inv: str) -> Iterator[None]:
    """期间把自建存货改为要检验，单据清掉后改回。"""
    depth = len(run.undo)
    if run.cell(inv_flags_sql(inv, {"bPropertyCheck": 1})) != "1":
        raise _Fail("存货没能改为要检验")
    try:
        yield
    finally:
        run.settle(len(run.undo) - depth)
        if run.cell(inv_flags_sql(inv, {"bPropertyCheck": 0})) != "1":
            raise _Fail("存货没能改回免检")


def _inspected(run: _Run, base: shelf_docs._Po) -> str:
    """到货 4 件，检验合格 3 件、不良 1 件：检验单分两次入库，不良品处理单（让步接收）入库 1 件。"""
    if why := _not_ready(run.env, run.spec, INCOMING.check_biz):
        return "参照检验单略过：" + why
    try:
        src = replace(source(run), inv=base.item.inv, wh=base.wh)
        with _to_inspect(run, base.item.inv):
            return _from_check(run, base, src)
    except _NotApplicable as exc:
        return "参照检验单略过：" + str(exc)


def _arrived(run: _Run, base: shelf_docs._Po, src: Source) -> tuple[str, str]:
    """带生产日期、失效日期和保质期的到货单（4 件）：到货单、到货行。"""
    item, (po, po_line) = base.item, order(run, src, 4)
    doc = _gen(run, "arrival", ("purchase_order", int(po), int(po_line)), 4, base.wh)
    line = run.cell(arrival_line_sql(doc))
    if run.cell(arrival_dates_sql(int(line), item.made, item.valid, int(str(SHELF_DAYS["imassdate"])))) != "1":
        raise _Fail("没能写到货行的批次日期")
    verify(run, "arrival", doc)
    return str(doc), line


def _from_check(run: _Run, base: shelf_docs._Po, src: Source) -> str:
    head = _head(run, src.project, src.person, 353, qmi_def_sql())
    inspect = inspected(run, "qm_incoming_inspect", _arrived(run, base, src), _fill(run, 351), 4)
    check = _single(run, INCOMING, inspect, (4, 1), head)
    copied = _gen(run, "purchase_in", ("qm_incoming_check", check, check), 2, base.wh, cbatch=LOT)
    _received_line(run, base, copied, "参照检验单不给日期")
    verify(run, "purchase_in", copied)
    made, valid = span(run.env.today, 1)
    given = {"cbatch": LOT2, "dmadedate": made, "dvdate": valid}
    stated = _gen(run, "purchase_in", ("qm_incoming_check", check, check), 1, base.wh, **given)
    _received_line(run, base, stated, "参照检验单，请求给日期", (LOT2, made, valid))
    return f"参照检验单 {check} 生成入库 {copied}（日期取到货行）、{stated}（取请求）；" + _rejected(run, base, check)


def _rejected(run: _Run, base: shelf_docs._Po, check: int) -> str:
    flow = replace(INCOMING, flow=2)
    picked, why = choices(run.env, run.spec, flow)
    if picked is None:
        return "参照不良品处理单略过：" + why
    request = body(flow, replace(picked, check=check, qty=1, inv=base.item.inv))
    payload = run.ok("/v1/vouchers/generate", request, "生成不良品处理单")
    doc = int(payload["id"])
    run.drop(flow.kind, doc)
    if not (payload.get("wf") or {}).get("controlled"):
        verify(run, flow.kind, doc)
    elif why := _not_ready(run.env, run.spec, flow.biz):
        return "参照不良品处理单略过：" + why
    else:
        _approved(run, flow.kind, flow.biz, doc)
    line = int(run.cell(reject_line_sql(str(doc))).partition("|")[0])
    stored = _gen(run, "purchase_in", (flow.kind, doc, line), 1, base.wh, cbatch=LOT)
    _received_line(run, base, stored, "参照不良品处理单")
    verify(run, "purchase_in", stored)
    return f"参照不良品处理单 {doc} 生成入库 {stored}（日期取到货行）"
