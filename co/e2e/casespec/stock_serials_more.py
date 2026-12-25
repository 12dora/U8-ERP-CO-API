"""stock-serials-gen 的后一半步骤：参照检验单、领料申请单，混合明细行，销售出库拆成多张、多行。

采购入库参照来料检验单、产成品入库参照产品检验单：现建「订单 → 到货 / 报检 → 检验（审批通过）」（qm_chain），存货临时改为要检验。
材料出库参照无来源领料申请单。混合明细行：同一张其他入库里，一行带序列号、一行数量多而不带、一行再带。
销售出库：三行发货单分到两个仓库，生成两张出库单，其中一张两行；批次存货的一个发货行按批号拆成两行；发货单已录序列号时只出其中一个，
按批号拆行而没有逐行给出序列号时被拒。
"""

from __future__ import annotations

from collections.abc import Iterator
from contextlib import contextmanager
from dataclasses import replace

from co.e2e.casespec import stock_serials_gen_sql as q
from co.e2e.casespec.made_inv_sql import inv_flags_sql
from co.e2e.casespec.material_app_sql import ma_sql
from co.e2e.casespec.qm_chain import _single, incoming, source
from co.e2e.casespec.qm_merge import _fill
from co.e2e.casespec.qm_merge_reject import _head, inspected
from co.e2e.casespec.qm_reject import INCOMING, PRODUCT, Flow
from co.e2e.casespec.qm_wf_cycles import _not_ready
from co.e2e.casespec.qm_write_sql import qmi_def_sql, qmp_def_sql, qmp_src_sql
from co.e2e.casespec.stock_multibin_sql import order_line_sql
from co.e2e.casespec.stock_plus import _dispatch, _Fail, _NotApplicable, _sale_order, _sale_order_lines
from co.e2e.casespec.stock_serials_site import (
    _CREATE, _GEN, _GONE, _IN, _OUT, _STOCK, Steps, _order, _row, _Site, customer, stock_in,
)

WF_ROUTES = tuple("/v1/workflow/" + act for act in ("submit", "approve", "abandon", "withdraw"))
_LOT_A, _LOT_B = "E2ESGA", "E2ESGB"


@contextmanager
def _to_inspect(site: _Site, flow: Flow) -> Iterator[None]:
    """步骤期间把存货改为要检验；步骤做完时先删掉它建的单据再改回。"""
    run = site.run
    if why := _not_ready(run.env, run.spec, flow.check_biz):
        raise _NotApplicable(why)
    base = len(run.undo)
    if run.cell(inv_flags_sql(site.inv, {"bPropertyCheck": 1})) != "1":
        raise _Fail("存货没能改为要检验")
    try:
        yield
        run.settle(len(run.undo) - base)
    finally:
        restored = run.cell(inv_flags_sql(site.inv, {"bPropertyCheck": 0})) == "1"
    if not restored:
        raise _Fail("存货没能改回免检")


def _received(site: _Site, kind: str, body: dict, sns: list[str], what: str) -> None:
    """入库：保存、审核、删除各核对一次状态。"""
    doc = site.saved(kind, body, sns, what)
    site.states(sns, _IN, what + "保存后")
    site.audited(kind, doc)
    site.states(sns, _STOCK, what + "审核后")
    site.undo(2, sns, "", what + "删除后")


def _incoming_check(site: _Site) -> None:
    run = site.run
    with _to_inspect(site, INCOMING):
        src = replace(source(run), inv=site.inv, wh=site.wh)
        head = _head(run, src.project, src.person, 353, qmi_def_sql())
        _arrival, doc, line = incoming(run, src, 3)
        check = _single(run, INCOMING, (doc, line), (3, 0), head)
        sns = site.fresh(2)
        body = {"id": check, "source_type": INCOMING.source, "head": {"cwhcode": site.wh}, "lines": [_row(str(check), sns)]}
        _received(site, "purchase_in", body, sns, "采购入库参照来料检验单")


def _product_check(site: _Site) -> None:
    run = site.run
    with _to_inspect(site, PRODUCT):
        parts, person = run.pick(qmp_src_sql(), 4), run.cell(q.checker_sql(site.dep))
        if parts is None or not person:
            raise _NotApplicable("挑不到产品检验方案或检验员")
        order = _order(site, site.inv, [])
        if run.cell(q.qc_flag_sql(order)) != "1":
            raise _NotApplicable("新建的生产订单行不要求检验")
        head = _head(run, parts[2], person, 354, qmp_def_sql())
        made = inspected(run, "qm_product_inspect", (str(order), run.cell(order_line_sql(order))), _fill(run, 352), 3)
        check = _single(run, PRODUCT, made, (3, 0), head)
        sns = site.fresh(2)
        body = {"id": check, "source_type": PRODUCT.source, "lines": [_row(str(check), sns)],
                "head": {"cwhcode": site.wh, "crdcode": site.rd_in, "ddate": run.env.today}}
        _received(site, "product_in", body, sns, "产成品入库参照产品检验单")


def _material_app(site: _Site) -> None:
    run, sns = site.run, site.stock[:2]
    head = {"dDate": run.env.today, "cDepCode": site.dep, "cRdCode": site.rd_out}
    line = {"cInvCode": site.inv, "iQuantity": 3, "cWhCode": site.wh}
    app = run.made(_CREATE, {"type": "material_app", "head": head, "lines": [line]}, "新建领料申请单")
    run.drop("material_app", app)
    site.audited("material_app", app)
    body = {"id": app, "source_type": "material_app", "lines": [_row(run.cell(ma_sql("ma_line", str(app), {})), sns)],
            "head": {"cWhCode": site.wh, "cRdCode": site.rd_out, "dDate": run.env.today}}
    out = site.saved("material_out", body, sns, "材料出库参照领料申请单")
    site.states(sns, _OUT, "材料出库参照领料申请单保存后")
    site.audited("material_out", out)
    site.states(sns, _GONE, "材料出库参照领料申请单审核后")
    site.undo(2, sns, _STOCK, "材料出库参照领料申请单删除后")


def _mixed(site: _Site) -> None:
    """带和不带序列号的行在同一张单据里：每行的序列号落在自己的行上，没带的行为空。"""
    run, (a, b, c) = site.run, site.fresh(3)
    head = {"cWhCode": site.wh, "cRdCode": site.rd_in, "cDepCode": site.dep, "dDate": run.env.today}
    base = {"cInvCode": site.inv, "iUnitCost": 1}
    lines = [{**base, "iQuantity": 1, "serials": [a]}, {**base, "iQuantity": 5000}, {**base, "iQuantity": 2, "serials": [b, c]}]
    doc = run.made(_CREATE, {"type": "other_in", "head": head, "lines": lines}, "新建混合明细行的其他入库")
    run.drop("other_in", doc)
    got, want = site.by_line("other_in", [doc], "irowno"), {("1",): [a], ("2",): [], ("3",): [b, c]}
    if got != want:
        raise _Fail(f"混合明细行：各行序列号应为 {want}，实为 {got}"[:240])
    site.states([a, b, c], _IN, "混合明细行保存后")
    site.undo(1, [a, b, c], "", "混合明细行删除后")


def _outs(site: _Site, body: dict, keys: tuple[str, ...], want: dict[tuple[str, ...], list[str]], count: int) -> None:
    """生成销售出库，核对张数和各行的序列号，再逐张审核。"""
    run, sns = site.run, [sn for part in want.values() for sn in part]
    payload = run.ok(_GEN, {"type": "sale_out", **body}, "生成销售出库单")
    docs = [int(doc) for doc in payload.get("ids") or [payload["id"]]]
    for doc in docs:
        run.drop("sale_out", doc)
    if len(docs) != count:
        raise _Fail(f"应生成 {count} 张销售出库单，实为 {docs}")
    if (got := site.by_line("sale_out", docs, *keys)) != {key: sorted(part) for key, part in want.items()}:
        raise _Fail(f"销售出库各行序列号应为 {want}，实为 {got}"[:240])
    site.states(sns, _OUT, "销售出库保存后")
    for doc in docs:
        site.audited("sale_out", doc)
    site.states(sns, _GONE, "销售出库审核后")
    site.undo(2 * count, sns, _STOCK, "销售出库删除后")


def _sale_split(site: _Site) -> None:
    run = site.run
    if not site.wh2:
        raise _NotApplicable("账套没有第二个仓库")
    parts, other = customer(run), site.fresh(1)
    stock_in(site, site.wh2, [(other, {})])
    rows = [(site.wh, site.stock[:1]), (site.wh, site.stock[1:]), (site.wh2, other)]
    order = _sale_order_lines(run, [*parts, site.inv], [(len(sns), 1) for _, sns in rows])
    order_lines = run.cells(q.order_lines_sql(order))
    lines = [{"source_line_id": int(line), "quantity": len(sns), "cWhCode": wh} for line, (wh, sns) in zip(order_lines, rows, strict=True)]
    head = {"cWhCode": site.wh, "dDate": run.env.today}
    disp = run.made(_GEN, {"type": "dispatch", "id": order, "head": head, "lines": lines}, "参照订单生成两个仓库的发货单")
    run.drop("dispatch", disp)
    site.audited("dispatch", disp)
    sources = [run.cell(q.dispatch_line_sql(disp, line)) for line in order_lines]
    want = {(line,): sns for line, (_, sns) in zip(sources, rows, strict=True)}
    body = {"id": disp, "lines": [_row(line, sns) for (line,), sns in want.items()]}
    _outs(site, body, ("idlsid",), want, 2)


def _sale_lots(site: _Site) -> None:
    run, parts = site.run, customer(site.run)
    lot = site.twin({"bInvBatch": 1})
    first, second = lot.fresh(3), lot.fresh(2)
    stock_in(lot, lot.wh, [(first, {"cBatch": _LOT_A}), (second, {"cBatch": _LOT_B})])
    disp, line = _dispatch(run, _sale_order(run, [*parts, lot.inv], 3), lot.wh, 3, _LOT_A)
    want = {(line, _LOT_A): first[:1], (line, _LOT_B): second}
    body = {"id": disp, "lines": [{**_row(line, sns), "cbatch": batch} for (_, batch), sns in want.items()]}
    _outs(lot, body, ("idlsid", "cbatch"), want, 1)


def _sale_recorded(site: _Site) -> None:
    """发货单已录 2 个序列号：U8 只收发货单上的；部分出库时没给序列号被拒，给出其中一个后只占用这一个。"""
    run, (a, b, c) = site.run, site.stock[:3]
    disp, line = _dispatch(run, _sale_order(run, [*customer(run), site.inv], 2), site.wh, 2, "")
    for sn in (a, b):
        if run.cell(q.dispatch_serial_sql(disp, line, site.wh, sn)) != "1":
            raise _Fail("没能给发货单写序列号")
    part = {"source_line_id": int(line), "quantity": 1}
    for what, row in (("部分出库没给序列号", part), ("序列号不在发货单上", {**part, "serials": [c]})):
        status, payload = run.send(_GEN, {"type": "sale_out", "id": disp, "lines": [row]})
        if status != 409:
            raise _Fail(f"{what}：应 409，实为 {status} {payload.get('message')}"[:240])
    out = site.saved("sale_out", {"id": disp, "lines": [{**part, "serials": [b]}]}, [b], "销售出库参照已录序列号的发货单")
    if (used := run.cell(q.dispatch_used_sql(disp))) != b:
        raise _Fail(f"发货单上已出库的序列号应为 {b}，实为 {used or '空'}")
    site.audited("sale_out", out)
    site.states([b], _GONE, "销售出库审核后")


def _sale_recorded_lots(site: _Site) -> None:
    """发货单已录 2 个序列号，按批号拆成两行、只给第一行序列号：409，发货单上的序列号没有被占用。"""
    run = site.run
    lot = site.twin({"bInvBatch": 1})
    first, second = lot.fresh(2), lot.fresh(1)
    stock_in(lot, lot.wh, [(first, {"cBatch": _LOT_A}), (second, {"cBatch": _LOT_B})])
    disp, line = _dispatch(run, _sale_order(run, [*customer(run), lot.inv], 2), lot.wh, 2, _LOT_A)
    for sn in first:
        if run.cell(q.dispatch_serial_sql(disp, line, lot.wh, sn)) != "1":
            raise _Fail("没能给发货单写序列号")
    row = {"source_line_id": int(line), "quantity": 1}
    lines = [{**row, "cbatch": _LOT_A, "serials": first[:1]}, {**row, "cbatch": _LOT_B}]
    status, payload = run.send(_GEN, {"type": "sale_out", "id": disp, "lines": lines})
    message = str(payload.get("message"))
    if status != 409 or "每一行都要用 serials" not in message:
        raise _Fail(f"拆行只给一行序列号：应 409 要求逐行给出，实为 {status} {message}"[:240])
    if used := run.cell(q.dispatch_used_sql(disp)):
        raise _Fail(f"被拒后发货单上的序列号仍被占用：{used}")


MORE_STEPS: Steps = (
    ("采购入库参照来料检验单", _incoming_check),
    ("产成品入库参照产品检验单", _product_check),
    ("材料出库参照领料申请单", _material_app),
    ("混合明细行", _mixed),
    ("销售出库多张多行", _sale_split),
    ("销售出库按批号拆行", _sale_lots),
    ("销售出库参照已录序列号的发货单", _sale_recorded),
    ("已录序列号的发货单按批号拆行", _sale_recorded_lots),
)
