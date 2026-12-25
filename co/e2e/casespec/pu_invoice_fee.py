"""运费发票（cPBVBillType=03）用例：单据本身，以及应付一侧的各种处理。

自建一个「应税劳务」存货（按免检的外购存货复制，SQL 改标志），供应商、部门、采购类型同 made_inv 的挑单；用完全部删除。
purchase-invoice-freight：应税内含按价税合计（不给数量）和按含税单价两行 → 读取、列表 → 改税率、改金额 → 复核 → 采购结算与手工结算
  都 409 → 取消复核 → 删除；红字、应税外加、外币各一张；专用发票的费用标志按存货的应税劳务属性；
  拒绝项：普通存货 409、参照生单 400、专用发票带 iorisum 400、税率到 100 400、
  没有数量的行只改单价 400、iorisum 为空 400。
purchase-invoice-freight-ap：运费发票 → 应付审核 → 制单 → 重做 → 付款 → 手工核销、自动核销、单据追溯，逐步撤回；取消制单连带弃审；
  另一张蓝字与红字运费发票对冲、应收冲应付（挑得到销售发票时）、并账，各自取消后余额复原。
purchase-invoice-freight-gain：外币运费发票应付审核后做汇兑损益，再取消；供应商没有外币控制科目时 N/A。
note-endorse-freight：票据背书冲运费发票，流程同 note-endorse-cycle。
步骤 kind 为 "custom"，sql_name 是操作名（PU_INVOICE_FEE_OPS 并入 ops_run）。挑不到数据记 N/A。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal
from typing import NamedTuple

from co.e2e.account_values import fx_currency
from co.e2e.casespec import pu_invoice_fee_sql as q
from co.e2e.casespec.arap_proc_sql import merge_pick_sql
from co.e2e.casespec.chain_arap import DROP, RED_OFFSET, UNDO_PROCESS, UNDO_WRITEOFF, VOUCHER, WRITEOFF, Bill, Money, Party
from co.e2e.casespec.chain_arap import audit, pay, ready, red_offset, voucher, writeoff
from co.e2e.casespec.chain_base import ANY, MORE, Chain
from co.e2e.casespec.chain_sql import ledger_watch, purchase_invoice_watch
from co.e2e.casespec.env import Env
from co.e2e.casespec.made_inv import ARC_CREATE, ARC_DELETE, Made, made_guard, made_inventory
from co.e2e.casespec.made_inv_sql import shelf_made_pick_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.notes_more import endorse_cycle
from co.e2e.casespec.pu_invoice_more import _action, _expect, _head, _line_id
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable, _Run

KIND = "purchase_invoice"
FREIGHT = "03"
_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_UPDATE = "/v1/vouchers/update"
_DELETE = "/v1/vouchers/delete"
_LOAD = "/v1/vouchers/load"
_LIST = "/v1/vouchers/list"
_REDO = "/v1/arap/voucher/redo"
_AUTO = "/v1/arap/writeoff/auto"
_DETAIL = "/v1/reports/arap_detail"
_TRACE = "/v1/reports/doc_trace"
_GAIN = "/v1/arap/exchange_gain"
_UNDO_GAIN = "/v1/arap/exchange_gain/cancel"
_MERGE = "/v1/arap/merge"
_TRANSFER = "/v1/arap/transfer"
_NOTES = ("/v1/notes/create", "/v1/notes/process", "/v1/notes/get", "/v1/notes/delete")
_RATE = 9
_FX_RATE = 7.1
_FLAGS = {"bService": 1, "bPurchase": 1}


class Fee(NamedTuple):
    """自建的费用存货、普通存货，供应商、部门、采购类型。"""

    inv: str
    goods: str
    ven: str
    dep: str
    ptype: str


def _seed(run: _Run, made: Made) -> Fee:
    parts = run.pick(shelf_made_pick_sql(), 5)
    if parts is None:
        raise _NotApplicable("账套挑不到可作模板的外购简单存货，或没有普通采购的供应商和部门")
    _wh, goods, ven, dep, ptype = parts
    return Fee(made_inventory(run, made, goods, "9198", _FLAGS), goods, ven, dep, ptype)


def _request(run: _Run, fee: Fee, lines: list[dict], **more: object) -> dict:
    head = _head(run, cvencode=fee.ven, cdepcode=fee.dep, cptcode=fee.ptype)
    head.update({"cPBVBillType": FREIGHT, **more})
    return {"type": KIND, "head": head, "lines": [{"cinvcode": fee.inv, "itaxrate": _RATE, **line} for line in lines]}


def _made(run: _Run, body: dict, what: str) -> int:
    doc = run.made(_CREATE, body, "新增" + what)
    run.drop(KIND, doc)
    return doc


def _rows(run: _Run, doc: int, want: tuple[str, ...], what: str) -> list[int]:
    """逐行核对（费用标志、扣税类别、数量、无税金额、税额、价税合计、本币价税合计）；返回行主键。"""
    rows = [cell.split("|", 1) for cell in run.cells(q.rows_sql(doc))]
    got = tuple(row[1] for row in rows)
    _expect(got == want, f"{what}的行为 {got}，应为 {want}")
    return [_line_id(row[0], "发票行") for row in rows]


def _refuse(run: _Run, route: str, body: dict, want: tuple[int, str], what: str) -> None:
    status, payload = run.send(route, body)
    if status == 200 and payload.get("id"):
        run.drop(str(body["type"]), int(payload["id"]))
    ok = status == want[0] and want[1] in str(payload.get("message"))
    _expect(ok, f"{what}应 {want[0]}「{want[1]}」，实际 {status} {payload.get('message')}"[:240])


# ---- 单据 ----


def _edit(run: _Run, fee: Fee) -> int:
    doc = _made(run, _request(run, fee, [{"iorisum": "1000.33"}, {"ipbvquantity": 3, "ioritaxcost": 100}]), "运费发票")
    rows = _rows(run, doc, ("1|1|0|910.30|90.03|1000.33|1000.33", "1|1|3|273.00|27.00|300.00|300.00"), "应税内含")
    status, payload = run.send(_LOAD, {"type": KIND, "id": doc})
    _expect(status == 200 and payload["head"].get("cPBVBillType") == FREIGHT, "读取的发票类型不是 03")
    page = run.ok(_LIST, {"type": KIND, "filter": {"code": payload["code"]}}, "列表")
    _expect([item.get("bill_type") for item in page["items"]] == [FREIGHT], "列表里的发票类型不是 03")
    for cells, want in (({"ioricost": 100}, "数量"), ({"iorisum": ""}, "iorisum")):
        change = {"type": KIND, "id": doc, "head": {}, "lines": [{"op": "update", "line_id": rows[0], **cells}]}
        _refuse(run, _UPDATE, change, (400, want), f"只有价税合计的行改 {cells}")
    lines = [{"op": "update", "line_id": rows[0], "iorisum": 200, "itaxrate": 6},
             {"op": "update", "line_id": rows[1], "ipbvquantity": 4}]
    run.ok(_UPDATE, {"type": KIND, "id": doc, "head": {}, "lines": lines}, "修改运费发票")
    _rows(run, doc, ("1|1|0|188.00|12.00|200.00|200.00", "1|1|4|364.00|36.00|400.00|400.00"), "修改后")
    _action(run, doc, "verify")
    run.unverify(KIND, doc)
    head = {"settle_date": run.env.today}
    _refuse(run, _GEN, {"type": "purchase_settle", "source_type": KIND, "id": doc, "head": head}, (409, "运费发票"), "采购结算")
    pair = [{"invoice_line_id": rows[1], "quantity": 4}, {"invoice_line_id": rows[0], "quantity": -4}]
    _refuse(run, _CREATE, {"type": "purchase_settle", "head": head, "lines": pair}, (409, "运费发票"), "手工结算")
    run.settle(2)
    status, _payload = run.send(_LOAD, {"type": KIND, "id": doc})
    _expect(status == 404, "删除后仍能读取")
    return doc


def _others(run: _Run, fee: Fee) -> str:
    red = _made(run, _request(run, fee, [{"iorisum": "33.33"}, {"ipbvquantity": 2, "ioritaxcost": 50}], red=True), "红字运费发票")
    _rows(run, red, ("1|1|0|-30.33|-3.00|-33.33|-33.33", "1|1|-2|-91.00|-9.00|-100.00|-100.00"), "红字")
    _action(run, red, "verify")
    run.unverify(KIND, red)
    outside = _made(run, _request(run, fee, [{"iorisum": "1000.33"}], idiscounttaxtype=0), "应税外加的运费发票")
    _rows(run, outside, ("1|0|0|917.73|82.60|1000.33|1000.33",), "应税外加")
    run.settle(3)
    currency = fx_currency(run.env.bag)
    if not currency:
        return f"红字 {red}、应税外加 {outside}，账套没有外币"
    fx = _made(run, _request(run, fee, [{"iorisum": 100}], cexch_name=currency, cexchrate=_FX_RATE), "外币运费发票")
    _rows(run, fx, ("1|1|0|91.00|9.00|100.00|710.00",), "外币")
    run.settle(1)
    return f"红字 {red}、应税外加 {outside}、外币 {fx}"


def _special_flag(run: _Run, fee: Fee) -> None:
    """红字专用发票（不受「普通业务必有订单」限制）：费用标志按存货的应税劳务属性。"""
    price = {"ipbvquantity": 1, "ioricost": 100}
    body = _request(run, fee, [price, {**price, "cinvcode": fee.goods}], cPBVBillType="01", red=True)
    doc = _made(run, body, "红字专用发票")
    tail = "|0|-1|-100.00|-9.00|-109.00|-109.00"
    _rows(run, doc, ("1" + tail, "0" + tail), "专用发票")
    run.settle(1)


def _freight_body(run: _Run, made: Made) -> tuple[str, str]:
    fee = _seed(run, made)
    goods = fee._replace(inv=fee.goods)
    _refuse(run, _CREATE, _request(run, goods, [{"iorisum": 10}]), (409, "不是应税劳务属性"), "普通存货")
    head = _head(run) | {"cPBVBillType": FREIGHT}
    _refuse(run, _GEN, {"type": KIND, "id": 1, "head": head, "lines": [{"source_line_id": 1, "quantity": 1}]}, (400, "运费发票"), "参照生单")
    _refuse(run, _CREATE, _request(run, fee, [{"ipbvquantity": 1, "iorisum": 10}], cPBVBillType="01"), (400, "iorisum"), "专用发票按价税合计")
    high = _request(run, fee, [{"ipbvquantity": 1, "ioricost": 100}], ipbvtaxrate=110)
    del high["lines"][0]["itaxrate"]
    _refuse(run, _CREATE, high, (400, "税率"), "表头税率 110")
    _special_flag(run, fee)
    doc = _edit(run, fee)
    return "PASS", f"运费发票 {doc}：新增、修改、复核、结算 409、删除；{_others(run, fee)}"


# ---- 应付一侧 ----


def _bill(chain: Chain, party: Party, name: str, body: dict) -> Bill:
    """新增、复核、应付审核一张单行运费发票。"""
    run = chain.run

    def act() -> int:
        doc = _made(run, body, "运费发票")
        _action(run, doc, "verify")
        run.unverify(KIND, doc)
        return doc

    doc = chain.stage("运费发票", act)
    line = _line_id(run.cells(q.rows_sql(doc))[0].split("|", 1)[0], "发票行")
    chain.add(purchase_invoice_watch(name, line), audited=1, ap_audited=0)
    return audit(chain, party, name, (KIND, doc, line))


def _redo(run: _Run, pz: str) -> None:
    ask = {"flag": "AP", "type": KIND, "pz_id": pz, "digest": "CO桥回归运费"}
    dry = run.ok(_REDO, {**ask, "dry_run": True}, "预演重做")
    done = run.ok(_REDO, {**ask, "expect": {"rows_hash": dry["rows_hash"]}}, "重做凭证")
    _expect(all(row.get("digest") == ask["digest"] for row in done.get("after") or [{}]), "重做后摘要未更新")


def _ledger_name(run: _Run, party: Party, bill: Bill) -> None:
    """往来明细账里能查到这张发票，类型名是运费发票。"""
    body = {"side": "ap", "partner": party.code, "date_from": run.env.today, "date_to": run.env.today}
    rows = run.ok(_DETAIL, body, "往来明细账").get("items") or []
    names = {row.get("doc_type_name") for row in rows if row.get("doc_code") == bill.no.code}
    _expect(names == {"运费发票"}, f"往来明细账的类型名为 {names}")


def _auto(chain: Chain, party: Party, paid: Bill, bill: Bill) -> str:
    """自动核销，只核这张付款单和这张发票。"""
    run = chain.run
    ask = {"flag": "AP", "partner": party.code, "receipt": {"type": paid.kind, "id": paid.doc},
           "targets": [{"type": KIND, "id": bill.doc}]}

    def act() -> str:
        batches = run.ok(_AUTO, ask, "自动核销").get("batches") or []
        _expect(len(batches) == 1, f"自动核销应有 1 批，实际 {len(batches)}")
        number = str(batches[0]["cancel_no"])
        run.undo.append((UNDO_WRITEOFF, {"flag": "AP", "cancel_no": number}, "取消核销"))
        return number

    moves = {"ledger.procs": MORE, "ledger.balance": ANY, "ledger.balance_fc": ANY, "fund.open_fc": paid.fc,
             "bill_open.fc": -bill.fc, "bill_open.home": -bill.home}
    return chain.stage("自动核销", act, moves)


def _pay_cycle(run: _Run, fee: Fee, party: Party) -> str:
    """应付审核 → 制单 → 重做 → 付款 → 手工核销、取消 → 自动核销，再逐步撤回。"""
    fund = ready(run, "AP", party.money, True)
    chain = Chain(run, [ledger_watch("AP", fee.ven)])
    bill = _bill(chain, party, "bill", _request(run, fee, [{"iorisum": 109}]))
    _ledger_name(run, party, bill)
    pz = voucher(chain, party, [bill])
    chain.stage("重做凭证", lambda: _redo(run, pz))
    paid = pay(chain, party, fund, [bill])
    writeoff(chain, party, paid, [bill])
    chain.step_back()
    number = _auto(chain, party, paid, bill)
    nodes = run.ok(_TRACE, {"type": KIND, "id": bill.doc}, "单据追溯").get("nodes") or []
    _expect(("ap_payment", paid.doc) in {(node["type"], node["id"]) for node in nodes}, "单据追溯里没有核销它的付款单")
    return f"运费发票 {bill.doc} 制单 {pz} 并重做，自动核销 {number}" + chain.unwind()


def _drop_all(run: _Run, fee: Fee, party: Party) -> None:
    """取消制单连带弃审：凭证、应付审核一次撤掉。"""
    doc = _made(run, _request(run, fee, [{"iorisum": 50}]), "运费发票")
    _action(run, doc, "verify")
    run.unverify(KIND, doc)
    _action(run, doc, "arap_verify")
    pz = str(run.ok(VOUCHER, {"flag": party.flag, "type": KIND, "id": doc}, "制单")["pz_id"])
    body = {"flag": party.flag, "type": KIND, "pz_id": pz, "with_arap_unverify": True}
    run.ok(DROP, body, "取消制单并弃审")
    run.settle(2)


def _process(chain: Chain, route: str, body: dict, title: str, moves: dict) -> str:
    """一次应付处理（并账、应收冲应付）：登记取消动作，核对余额。"""
    run = chain.run

    def act() -> str:
        number = str(run.ok(route, body, title).get("cancel_no") or "")
        run.undo.append((UNDO_PROCESS, {"flag": body["flag"], "cancel_no": number}, "取消" + title))
        return number

    return chain.stage(title, act, {"ledger.procs": MORE, **moves})


def _gain_body(run: _Run, made: Made) -> tuple[str, str]:
    """外币运费发票的汇兑损益：汇率加 1，本币余额加原币金额，取消后复原。"""
    currency = fx_currency(run.env.bag)
    if not currency:
        raise _NotApplicable("账套没有外币")
    fee = _seed(run, made)
    party = Party("AP", fee.ven, fee.dep, "", Money(currency, Decimal(str(_FX_RATE))))
    chain = Chain(run, [ledger_watch("AP", fee.ven)])
    body = _request(run, fee, [{"iorisum": 100}], cexch_name=currency, cexchrate=_FX_RATE)
    try:
        bill = _bill(chain, party, "fx", body)
    except _Fail as exc:
        if "往来控制科目" in str(exc):
            raise _NotApplicable(f"供应商没有{currency}的应付控制科目") from exc
        raise
    ask = {"flag": "AP", "currency": currency, "rate": _FX_RATE + 1, "partners": [party.code]}

    def act() -> str:
        found = run.ok(_GAIN, ask, "汇兑损益").get("batches") or []
        run.undo.append((_UNDO_GAIN, {"flag": "AP", "cancel_nos": [one["cancel_no"] for one in found]}, "取消汇兑损益"))
        mine = [one for one in found if (one["type"], one["id"]) == (FREIGHT, bill.no.code)]
        _expect(len(mine) == 1 and Decimal(str(mine[0]["diff"])) == -bill.fc, f"汇兑损益的批次为 {mine}")
        return str(mine[0]["cancel_no"])

    moves = {"ledger.procs": MORE, "ledger.balance": ANY, "fx_open.home": bill.fc}
    return "PASS", f"运费发票 {bill.doc} 汇兑损益 {chain.stage('汇兑损益', act, moves)}" + chain.unwind()


def _merge(chain: Chain, party: Party, bill: Bill) -> str:
    target = chain.run.cell(q.other_vendor_sql(party.code))
    if not target:
        raise _NotApplicable("没有另一个未停用的供应商")
    body = {"flag": "AP", "from": party.code, "to": target, "lines": [{"type": FREIGHT, "id": bill.no.code}]}
    return _process(chain, _MERGE, body, "并账", {"ledger.balance": -bill.home, "ledger.balance_fc": -bill.fc,
                                               "blue_open.fc": ANY, "blue_open.home": ANY})


def _transfer(chain: Chain, party: Party, bill: Bill) -> str:
    sale = chain.run.pick(merge_pick_sql(chain.run.env.today), 4)
    if sale is None:
        return "挑不到销售发票，应收冲应付未跑"
    one = Decimal(1)
    body = {"flag": "AR", "customer": sale[0], "vendor": party.code,
            "ar_lines": [{"type": "26", "id": sale[1], "line_id": int(sale[2]), "amount": 1}],
            "ap_lines": [{"type": FREIGHT, "id": bill.no.code, "amount": 1}]}
    return _process(chain, _TRANSFER, body, "应收冲应付",
                    {"ledger.balance": -one, "ledger.balance_fc": -one, "blue_open.fc": -one, "blue_open.home": -one})


def _ap_body(run: _Run, made: Made) -> tuple[str, str]:
    fee = _seed(run, made)
    party = Party("AP", fee.ven, fee.dep, "", Money())
    note = _pay_cycle(run, fee, party)
    _drop_all(run, fee, party)
    chain = Chain(run, [ledger_watch("AP", fee.ven)])
    blue = _bill(chain, party, "blue", _request(run, fee, [{"iorisum": 300}]))
    red = _bill(chain, party, "red", _request(run, fee, [{"iorisum": 100}], red=True))
    numbers = [red_offset(chain, party, red, blue)]
    chain.step_back()
    numbers += [_transfer(chain, party, blue)]
    chain.step_back()
    numbers += [_merge(chain, party, blue)]
    return "PASS", note + "；" + "、".join(numbers) + chain.unwind()


def _endorse_body(run: _Run, made: Made) -> tuple[str, str]:
    fee = _seed(run, made)
    doc = _made(run, _request(run, fee, [{"iorisum": 300}]), "运费发票")
    code, line = run.cell(q.first_line_sql(doc)).split("|")
    for action, undo in (("verify", "unverify"), ("arap_verify", "arap_unverify")):
        _action(run, doc, action)
        run.undo.append((_VERIFY, {"type": KIND, "id": doc, "action": undo}, undo))
    return endorse_cycle(run, (FREIGHT, fee.ven, code, line))


# ---- 登记 ----


def _op(body: Callable[[_Run, Made], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    return lambda env, spec, _step: made_guard(env, spec, body)


PU_INVOICE_FEE_OPS = {
    "purchase_invoice_freight": _op(_freight_body),
    "purchase_invoice_freight_ap": _op(_ap_body),
    "purchase_invoice_freight_gain": _op(_gain_body),
    "note_endorse_freight": _op(_endorse_body),
}
_TAGS = frozenset(("new:purchase_invoice", "w:purchase_invoice", "arc:inventory", "period:close"))
_BASE = (ARC_CREATE, _CREATE, _VERIFY, _DELETE, ARC_DELETE)
_CASES = (
    ("purchase-invoice-freight", "运费发票新增（红字、应税外加、外币）、修改、复核、删除；普通存货、参照生单和采购结算都拒绝",
     frozenset(), (_GEN, _LOAD, _LIST, _UPDATE)),
    ("purchase-invoice-freight-ap", "运费发票应付审核、制单、重做、付款核销、红票对冲、应收冲应付、并账，逐步撤回到原值",
     frozenset(("gl", "new:gl:转", "new:gl:付", "new:ap_payment", "w:ap_payment", "w:sale_invoice")),
     (VOUCHER, _REDO, DROP, _DETAIL, _TRACE, WRITEOFF, _AUTO, UNDO_WRITEOFF, RED_OFFSET, _TRANSFER, _MERGE, UNDO_PROCESS)),
    ("purchase-invoice-freight-gain", "外币运费发票的汇兑损益：本币余额按新汇率调整，取消后复原", frozenset(), (_GAIN, _UNDO_GAIN)),
    ("note-endorse-freight", "票据背书冲运费发票：处理行、应付明细和发票余额都对，取消后复原",
     frozenset(("notes:AR", "new:ar_receipt", "w:ar_receipt")), (*_NOTES, UNDO_PROCESS)),
)


def pu_invoice_fee_cases() -> list[CaseSpec]:
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=name.replace("-", "_"), id_from="none"),), True, optional=True,
                 tags=_TAGS | tags, routes=_BASE + routes)
        for name, title, tags, routes in _CASES
    ]
