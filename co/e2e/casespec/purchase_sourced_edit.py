"""采购与有来源入库单生单改价及未审核修改扩展用例，全程自建自删。

purchase-gen-price-override：参照生单单价与税率覆盖（到货单 ← 采购订单、采购入库 ← 到货单 / 采购订单、
  采购发票 ← 采购入库，含普通发票 02），同时核对单价冲突 400、普通发票税率非 0 时 400。
purchase-sourced-edit-more：未审核状态下改单价/税率、增加数量、新增来源行（op=add）、超来源剩余 409、
  dry_run 不落库，覆盖到货单、到货拒收单、采购退货单、采购发票、参照采购订单和参照到货单的采购入库单。
"""

from __future__ import annotations

from datetime import datetime

from co.e2e.account_values import other_tax_rate, rate_text, tax_rate, taxed
from co.e2e.casespec import pu_settle_manual_sql as sm_sql
from co.e2e.casespec import purchase_sourced_edit_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_settle_manual import _line_id, _made_verified
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_UPD = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
CASE_GEN_PRICE = "purchase-gen-price-override"
CASE_EDIT_MORE = "purchase-sourced-edit-more"


class _TwoSeed:
    def __init__(self, parts: list[str]) -> None:
        self.wh, self.ven, self.dep, self.ptype, self.inv1, self.inv2 = (safe_lot(p) for p in parts)


def _seed(run: _Run) -> _TwoSeed:
    parts = run.pick(q.pick_two_invs_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套里挑不到 2 个不批次、不保质期、免检的外购存货")
    return _TwoSeed(parts)


def _expect(ok: bool, msg: str) -> None:
    if not ok:
        raise _Fail(msg)


def _want_cell(run: _Run, sql: str, want: str, what: str) -> None:
    got = run.cell(sql)
    _expect(got == want, f"{what} 应为 {want}，实际 {got}")


def _want_qty(run: _Run, sql: str, want: str, what: str) -> None:
    got = str(_dec(run.cell(sql)).normalize())
    _expect(got == want, f"{what} 应为 {want}，实际 {got}")


def _gross(run: _Run, net: int) -> float:
    return float(taxed(run.env.bag, net))


def _arr_want(run: _Run, net: int, qty: int) -> str:
    """到货类单据行的期望回读：含税单价|无税单价|税率|数量。"""
    return f"{taxed(run.env.bag, net)}|{net}.00|{rate_text(run.env.bag)}|{qty}.00"


def _in_want(run: _Run, net: int, qty: int) -> str:
    """入库单、发票行的期望回读：无税单价|含税单价|税率|数量。"""
    return f"{net}.00|{taxed(run.env.bag, net)}|{rate_text(run.env.bag)}|{qty}.00"


def _po_two(run: _Run, seed: _TwoSeed, qty: int) -> tuple[int, int, int]:
    head = {"cvencode": seed.ven, "cdepcode": seed.dep, "cptcode": seed.ptype, "dpodate": run.env.today, "cmemo": "PU-SRC-PO"}
    lines = [
        {"cinvcode": seed.inv1, "iquantity": qty, "iunitprice": 10, "ipertaxrate": tax_rate(run.env.bag)},
        {"cinvcode": seed.inv2, "iquantity": qty, "iunitprice": 10, "ipertaxrate": tax_rate(run.env.bag)},
    ]
    po = _made_verified(run, _CREATE, {"type": "purchase_order", "head": head, "lines": lines}, "新建两行采购订单")
    parts = run.pick(q.po_two_lines_sql(po), 2)
    _expect(parts is not None, f"回读不到采购订单 {po} 的两行")
    return po, int(parts[0]), int(parts[1])


def _inv_code(tag: str) -> str:
    return tag + datetime.now().strftime("%m%d%H%M%S")


def _refuse(run: _Run, route: str, body: dict, want: int | tuple[int, str], what: str) -> None:
    want_status, want_code = want if isinstance(want, tuple) else (want, "")
    status, payload = run.send(route, body)
    code = str(payload.get("code") or "")
    ok = status == want_status and (not want_code or code == want_code)
    _expect(ok, f"{what} 应 {want_status} {want_code}，实际 {status} {code} {payload.get('message')}")


def _gen_price_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    po, l1, l2 = _po_two(run, seed, 5)
    # 冲突单价 400
    _refuse(run, _GEN, {"type": "arrival", "id": po, "head": {"cWhCode": seed.wh},
                        "lines": [{"source_line_id": l1, "quantity": 2, "ioricost": 10, "ioritaxcost": _gross(run, 10)}]},
            400, "到货单生单同时给含税和无税单价")
    # 1. 到货单 ← 采购订单（覆盖含税单价，按账套缺省税率折回无税 15）
    arr = _made_verified(run, _GEN, {"type": "arrival", "id": po, "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                                     "lines": [{"source_line_id": l1, "quantity": 2, "ioritaxcost": _gross(run, 15), "itaxrate": tax_rate(run.env.bag)}]},
                         "到货单生单改价")
    _want_cell(run, q.arr_line_price_sql(arr), _arr_want(run, 15, 2), "到货单覆盖价格")
    arr_line = _line_id(run.cell(sm_sql.arrival_line_sql(arr)), "到货单行")
    # 2. 采购入库 ← 到货单（覆盖无税单价 iunitcost=20，含税单价按缺省税率算）
    pin_arr = run.made(_GEN, {"type": "purchase_in", "id": arr, "source_type": "arrival",
                              "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                              "lines": [{"source_line_id": arr_line, "quantity": 2, "iunitcost": 20, "itaxrate": tax_rate(run.env.bag)}]},
                       "采购入库参照到货单改价")
    run.drop("purchase_in", pin_arr)
    _want_cell(run, q.rd01_line_price_sql(pin_arr), _in_want(run, 20, 2), "到货入库覆盖价格")
    run.settle(1)  # 删掉到货入库，腾空退货/后续
    # 3. 采购入库 ← 采购订单（用另建的 PO2，避免与到货单同订单冲突）
    po2, p2l1, _p2l2 = _po_two(run, seed, 5)
    pin_po = _made_verified(run, _GEN, {"type": "purchase_in", "id": po2, "source_type": "purchase_order",
                                        "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                                        "lines": [{"source_line_id": p2l1, "quantity": 2, "ioritaxcost": _gross(run, 16), "itaxrate": tax_rate(run.env.bag)}]},
                            "采购入库参照订单改价")
    _want_cell(run, q.rd01_line_price_sql(pin_po), _in_want(run, 16, 2), "订单入库覆盖价格")
    rd_line = _line_id(run.cell(sm_sql.rd_line_sql(pin_po)), "入库行")
    # 4. 采购发票 ← 采购入库（专票 01 改无税单价 25；普票 02 给税率 13 拒绝 400；普票 02 ioricost 生单+修改生效）
    _refuse(run, _GEN, {"type": "purchase_invoice", "id": pin_po,
                        "head": {"cPBVCode": _inv_code("PVP"), "cPBVBillType": "02", "dPBVDate": run.env.today},
                        "lines": [{"source_line_id": rd_line, "quantity": 1, "ioricost": 25,
                                   "itaxrate": tax_rate(run.env.bag) or other_tax_rate(run.env.bag)}]},
            400, "普通采购发票税率非 0")
    inv = run.made(_GEN, {"type": "purchase_invoice", "id": pin_po,
                          "head": {"cPBVCode": _inv_code("PVS"), "cPBVBillType": "01", "dPBVDate": run.env.today},
                          "lines": [{"source_line_id": rd_line, "quantity": 1, "ioricost": 25, "itaxrate": tax_rate(run.env.bag)}]},
                   "专票生单改价")
    run.drop("purchase_invoice", inv)
    _want_cell(run, q.inv_line_price_sql(inv), _in_want(run, 25, 1), "专票覆盖价格")
    _plain_inv_override(run, pin_po, rd_line, p2l1)
    # 5. 单价互斥：iunitcost + iprice → 400
    _refuse(run, _CREATE, {"type": "purchase_in",
                           "head": {"red": True, "cwhcode": seed.wh, "cvencode": seed.ven, "cdepcode": seed.dep,
                                    "cptcode": seed.ptype, "ddate": run.env.today},
                           "lines": [{"cinvcode": seed.inv1, "iquantity": 1, "iunitcost": 10, "iprice": 10, "itaxrate": tax_rate(run.env.bag)}]},
            400, "采购入库同时给 iunitcost 与 iprice")
    return "PASS", f"生单改价通过：到货 {arr}、入库 {pin_arr}/{pin_po}、专票 {inv}、普票 02 生单/改价均生效"


def _plain_inv_override(run: _Run, pin_po: int, rd_line: int, po_line: int) -> None:
    """普通发票（02）生单和修改传 ioricost 均生效，不沿用来源价；删除后累计数归零。"""
    head = {"cPBVCode": _inv_code("PVN"), "cPBVBillType": "02", "dPBVDate": run.env.today}
    run.ok(_GEN, {"type": "purchase_invoice", "id": pin_po, "dry_run": True, "head": head,
                  "lines": [{"source_line_id": rd_line, "quantity": 1, "ioricost": 25, "itaxrate": 0}]}, "普票02预演改价")
    inv02 = run.made(_GEN, {"type": "purchase_invoice", "id": pin_po, "head": head,
                            "lines": [{"source_line_id": rd_line, "quantity": 1, "ioricost": 25, "itaxrate": 0}]},
                     "普票02生单改价")
    run.drop("purchase_invoice", inv02)
    _want_cell(run, q.inv_line_price_sql(inv02), "25.00|25.00|0|1.00", "普票02生单 ioricost 覆盖")
    l1 = _line_id(run.cell(sm_sql.bill_line_sql(inv02)), "普票02行")
    run.ok(_UPD, {"type": "purchase_invoice", "id": inv02, "dry_run": True,
                  "lines": [{"op": "update", "line_id": l1, "ioricost": 30}]}, "普票02预演修改价格")
    run.ok(_UPD, {"type": "purchase_invoice", "id": inv02,
                  "lines": [{"op": "update", "line_id": l1, "ioricost": 30}]}, "普票02修改 ioricost")
    _want_cell(run, q.inv_line_price_sql(inv02), "30.00|30.00|0|1.00", "普票02修改后价格")
    _want_qty(run, q.po_inv_qty_sql(po_line), "2", "专票+普票后订单行 iInvQTY")
    run.settle(2)
    _want_qty(run, q.rd01_billed_sql(rd_line), "0", "删除两张发票后入库行 iSumBillQuantity")
    _want_qty(run, q.po_inv_qty_sql(po_line), "0", "删除两张发票后订单行 iInvQTY")


def _edit_arrival(run: _Run, seed: _TwoSeed) -> None:
    po, l1, l2 = _po_two(run, seed, 5)
    arr = run.made(_GEN, {"type": "arrival", "id": po, "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                          "lines": [{"source_line_id": l1, "quantity": 2}]}, "到货单生单 2")
    run.drop("arrival", arr)
    al1 = _line_id(run.cell(sm_sql.arrival_line_sql(arr)), "到货行")
    # 预演改价加量不落库
    run.ok(_UPD, {"type": "arrival", "id": arr, "dry_run": True,
                  "lines": [{"op": "update", "line_id": al1, "iquantity": 4, "ioritaxcost": _gross(run, 15)}]}, "到货单预演改价加量")
    _want_qty(run, q.po_arr_qty_sql(l1), "2", "预演后订单累计到货")
    # 真实修改：加量 2→4、改含税单价 16.95、新增来源行 l2 数量 3
    run.ok(_UPD, {"type": "arrival", "id": arr, "lines": [
        {"op": "update", "line_id": al1, "iquantity": 4, "ioritaxcost": _gross(run, 15), "itaxrate": tax_rate(run.env.bag)},
        {"op": "add", "source_line_id": l2, "iquantity": 3, "ioricost": 12, "itaxrate": tax_rate(run.env.bag)},
    ]}, "到货单改价加量并新增行")
    _want_cell(run, q.arr_line_price_sql(arr), _arr_want(run, 15, 4), "到货单修改后价格与数量")
    _want_cell(run, q.po_arr_all_sql(l1), f"4.00|4.00|{4 * taxed(run.env.bag, 15)}", "到货单修改后订单行1 iArrQTY/fPoArrQuantity/iArrMoney")
    _want_cell(run, q.po_arr_all_sql(l2), f"3.00|3.00|{3 * taxed(run.env.bag, 12)}", "到货单新增行后订单行2 iArrQTY/fPoArrQuantity/iArrMoney")
    # 超来源剩余 409（到货单修改由桥 PuPoCap 拦截）
    _refuse(run, _UPD, {"type": "arrival", "id": arr, "lines": [{"op": "update", "line_id": al1, "iquantity": 6}]},
            409, "到货单超订单剩余加量")
    run.settle(1)  # 删到货单，断言三列全部归零
    _want_cell(run, q.po_arr_all_sql(l1), "0.00|0.00|0.00", "删除到货单后订单行1累计数归零")
    _want_cell(run, q.po_arr_all_sql(l2), "0.00|0.00|0.00", "删除到货单后订单行2累计数归零")
    run.settle(2)  # 弃审删 PO


def _edit_return_and_invoice(run: _Run, seed: _TwoSeed) -> None:
    po, l1, l2 = _po_two(run, seed, 5)
    arr = _made_verified(run, _GEN, {"type": "arrival", "id": po, "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                                     "lines": [{"source_line_id": l1, "quantity": 5}, {"source_line_id": l2, "quantity": 5}]},
                         "两行到货单")
    ap = run.pick(q.arr_two_lines_sql(arr), 2)
    _expect(ap is not None, f"回读不到到货单 {arr} 两行")
    al1, al2 = int(ap[0]), int(ap[1])
    # 先测到货拒收单：只能缩减，加量 400
    _edit_reject(run, seed, arr, al1)
    # 测到货入库修改（预演 + 单价、加量、新增行 + 超剩余 409）
    pin_a = run.made(_GEN, {"type": "purchase_in", "id": arr, "source_type": "arrival",
                            "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                            "lines": [{"source_line_id": al1, "quantity": 2}]}, "到货入库 2")
    run.drop("purchase_in", pin_a)
    rd_a1 = _line_id(run.cell(sm_sql.rd_line_sql(pin_a)), "到货入库行")
    run.ok(_UPD, {"type": "purchase_in", "id": pin_a, "dry_run": True,
                  "lines": [{"op": "update", "line_id": rd_a1, "iquantity": 4}]}, "到货入库预演加量")
    _want_qty(run, q.arr_valid_in_sql(al1), "2", "到货入库预演后 fValidInQuan 不变")
    run.ok(_UPD, {"type": "purchase_in", "id": pin_a, "lines": [
        {"op": "update", "line_id": rd_a1, "iquantity": 4, "ioritaxcost": _gross(run, 15), "itaxrate": tax_rate(run.env.bag)},
        {"op": "add", "source_line_id": al2, "iquantity": 3, "iunitcost": 12, "itaxrate": tax_rate(run.env.bag)},
    ]}, "到货入库改价加量新增行")
    _want_qty(run, q.arr_valid_in_sql(al1), "4", "到货入库修改后行1 fValidInQuan")
    _want_qty(run, q.arr_valid_in_sql(al2), "3", "到货入库新增行后行2 fValidInQuan")
    _refuse(run, _UPD, {"type": "purchase_in", "id": pin_a, "lines": [{"op": "update", "line_id": rd_a1, "iquantity": 6}]},
            409, "到货入库超剩余加量")
    # 审核该入库单，继续测退货单与采购发票修改
    run.ok(_VERIFY, {"type": "purchase_in", "id": pin_a, "action": "verify"}, "审核到货入库")
    run.unverify("purchase_in", pin_a)
    rp = run.pick(q.rd01_two_lines_sql(pin_a), 2)
    _expect(rp is not None, f"回读不到入库单 {pin_a} 两行")
    rl1, rl2 = int(rp[0]), int(rp[1])
    _edit_ret_branch(run, seed, arr, (al1, al2))
    _edit_inv_branch(run, pin_a, (rl1, rl2), (l1, l2))
    run.settle(2)  # 弃审删到货入库，断言 fValidInQuan 归零
    _want_qty(run, q.arr_valid_in_sql(al1), "0", "删到货入库后行1 fValidInQuan 归零")
    _want_qty(run, q.arr_valid_in_sql(al2), "0", "删到货入库后行2 fValidInQuan 归零")


def _edit_reject(run: _Run, seed: _TwoSeed, arr: int, al1: int) -> None:
    """到货拒收单维持只能缩减（加量 400、减量 200、预演不落库、删后归零）。"""
    rej = run.made(_GEN, {"type": "arrival_reject", "id": arr, "source_type": "arrival",
                          "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                          "lines": [{"source_line_id": al1, "quantity": 2}]}, "到货拒收单 2")
    run.drop("arrival_reject", rej)
    rl = _line_id(run.cell(sm_sql.arrival_line_sql(rej)), "拒收行")
    _refuse(run, _UPD, {"type": "arrival_reject", "id": rej, "lines": [{"op": "update", "line_id": rl, "iquantity": 3}]},
            400, "到货拒收单加量")
    run.ok(_UPD, {"type": "arrival_reject", "id": rej, "dry_run": True,
                  "lines": [{"op": "update", "line_id": rl, "iquantity": 1}]}, "到货拒收单预演减量")
    _want_qty(run, q.arr_refuse_qty_sql(al1), "2", "拒收预演后 fRefuseQuantity 不变")
    run.ok(_UPD, {"type": "arrival_reject", "id": rej,
                  "lines": [{"op": "update", "line_id": rl, "iquantity": 1}]}, "到货拒收单减量")
    _want_qty(run, q.arr_refuse_qty_sql(al1), "1", "拒收减量后 fRefuseQuantity")
    run.settle(1)
    _want_qty(run, q.arr_refuse_qty_sql(al1), "0", "删拒收单后 fRefuseQuantity 归零")


def _edit_ret_branch(run: _Run, seed: _TwoSeed, arr: int, lines: tuple[int, int]) -> None:
    al1, al2 = lines
    ret = run.made(_GEN, {"type": "purchase_return", "id": arr, "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                          "lines": [{"source_line_id": al1, "quantity": 1}]}, "采购退货单 1")
    run.drop("purchase_return", ret)
    ret_l1 = _line_id(run.cell(sm_sql.arrival_line_sql(ret)), "退货行")
    run.ok(_UPD, {"type": "purchase_return", "id": ret, "dry_run": True,
                  "lines": [{"op": "update", "line_id": ret_l1, "iquantity": 2}]}, "退货单预演加量")
    _want_qty(run, q.arr_ret_qty_sql(al1), "1", "退货预演后 fRetQuantity 不变")
    run.ok(_UPD, {"type": "purchase_return", "id": ret, "lines": [
        {"op": "update", "line_id": ret_l1, "iquantity": 2, "ioritaxcost": _gross(run, 15), "itaxrate": tax_rate(run.env.bag)},
        {"op": "add", "source_line_id": al2, "iquantity": 2, "ioricost": 12, "itaxrate": tax_rate(run.env.bag)},
    ]}, "退货单改价加量新增行")
    _want_qty(run, q.arr_ret_qty_sql(al1), "2", "退货修改后行1 fRetQuantity")
    _want_qty(run, q.arr_ret_qty_sql(al2), "2", "退货新增行后行2 fRetQuantity")
    _refuse(run, _UPD, {"type": "purchase_return", "id": ret, "lines": [{"op": "update", "line_id": ret_l1, "iquantity": 6}]},
            409, "退货单超可退数量加量")
    run.settle(1)
    _want_qty(run, q.arr_ret_qty_sql(al1), "0", "删退货单后行1 fRetQuantity 归零")
    _want_qty(run, q.arr_ret_qty_sql(al2), "0", "删退货单后行2 fRetQuantity 归零")


def _edit_inv_branch(run: _Run, pin_a: int, rlines: tuple[int, int], plines: tuple[int, int]) -> None:
    rl1, rl2 = rlines
    l1, l2 = plines
    inv = run.made(_GEN, {"type": "purchase_invoice", "id": pin_a,
                          "head": {"cPBVCode": _inv_code("PVE"), "cPBVBillType": "01", "dPBVDate": run.env.today},
                          "lines": [{"source_line_id": rl1, "quantity": 1}]}, "采购发票 1")
    run.drop("purchase_invoice", inv)
    inv_l1 = _line_id(run.cell(sm_sql.bill_line_sql(inv)), "发票行")
    run.ok(_UPD, {"type": "purchase_invoice", "id": inv, "dry_run": True,
                  "lines": [{"op": "update", "line_id": inv_l1, "ipbvquantity": 3}]}, "采购发票预演加量")
    _want_qty(run, q.rd01_billed_sql(rl1), "1", "发票预演后 iSumBillQuantity 不变")
    run.ok(_UPD, {"type": "purchase_invoice", "id": inv, "lines": [
        {"op": "update", "line_id": inv_l1, "ipbvquantity": 3, "ioricost": 20, "itaxrate": tax_rate(run.env.bag)},
        {"op": "add", "source_line_id": rl2, "ipbvquantity": 2, "ioritaxcost": _gross(run, 15), "itaxrate": tax_rate(run.env.bag)},
    ]}, "采购发票改价加量新增行")
    _want_cell(run, q.inv_line_price_sql(inv), _in_want(run, 20, 3), "采购发票修改后价格与数量")
    _want_qty(run, q.rd01_billed_sql(rl1), "3", "发票修改后入库行1累计开票")
    _want_qty(run, q.rd01_billed_sql(rl2), "2", "发票新增行后入库行2累计开票")
    _want_qty(run, q.po_inv_qty_sql(l1), "3", "发票修改后订单行1 iInvQTY")
    _want_qty(run, q.po_inv_qty_sql(l2), "2", "发票新增行后订单行2 iInvQTY")
    _refuse(run, _UPD, {"type": "purchase_invoice", "id": inv, "lines": [{"op": "update", "line_id": inv_l1, "ipbvquantity": 5}]},
            409, "采购发票超可开票数量加量")
    run.settle(1)
    _want_qty(run, q.rd01_billed_sql(rl1), "0", "删发票后入库行1 iSumBillQuantity 归零")
    _want_qty(run, q.rd01_billed_sql(rl2), "0", "删发票后入库行2 iSumBillQuantity 归零")
    _want_qty(run, q.po_inv_qty_sql(l1), "0", "删发票后订单行1 iInvQTY 归零")
    _want_qty(run, q.po_inv_qty_sql(l2), "0", "删发票后订单行2 iInvQTY 归零")


def _edit_pin_po(run: _Run, seed: _TwoSeed) -> None:
    po, l1, l2 = _po_two(run, seed, 5)
    pin = run.made(_GEN, {"type": "purchase_in", "id": po, "source_type": "purchase_order",
                          "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                          "lines": [{"source_line_id": l1, "quantity": 2}]}, "订单入库 2")
    run.drop("purchase_in", pin)
    rl1 = _line_id(run.cell(sm_sql.rd_line_sql(pin)), "订单入库行")
    run.ok(_UPD, {"type": "purchase_in", "id": pin, "dry_run": True,
                  "lines": [{"op": "update", "line_id": rl1, "iquantity": 4}]}, "订单入库预演加量")
    _want_qty(run, q.po_recv_qty_sql(l1), "2", "订单入库预演后 iReceivedQTY 不变")
    run.ok(_UPD, {"type": "purchase_in", "id": pin, "lines": [
        {"op": "update", "line_id": rl1, "iquantity": 4, "ioricost": 20, "itaxrate": tax_rate(run.env.bag)},
        {"op": "add", "source_line_id": l2, "iquantity": 3, "ioritaxcost": _gross(run, 15), "itaxrate": tax_rate(run.env.bag)},
    ]}, "订单入库改价加量新增行")
    _want_cell(run, q.rd01_line_price_sql(pin), _in_want(run, 20, 4), "订单入库修改后价格与数量")
    _want_qty(run, q.po_recv_qty_sql(l1), "4", "订单入库修改后行1累计入库")
    _want_qty(run, q.po_recv_qty_sql(l2), "3", "订单入库新增行后行2累计入库")
    _refuse(run, _UPD, {"type": "purchase_in", "id": pin, "lines": [{"op": "update", "line_id": rl1, "iquantity": 6}]},
            (409, "u8_rejected"), "订单入库超剩余加量")
    run.settle(1)
    _want_qty(run, q.po_recv_qty_sql(l1), "0", "删订单入库后行1 iReceivedQTY 归零")
    _want_qty(run, q.po_recv_qty_sql(l2), "0", "删订单入库后行2 iReceivedQTY 归零")


def _edit_more_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    _edit_arrival(run, seed)
    _edit_return_and_invoice(run, seed)
    _edit_pin_po(run, seed)
    return "PASS", "到货单、采购退货单、采购发票、订单/到货采购入库单均通过改价、加量、新增来源行与超量 409"


def pu_gen_price_override(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _gen_price_body)


def pu_sourced_edit_more(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _edit_more_body)


PURCHASE_SOURCED_EDIT_OPS = {
    "pu_gen_price_override": pu_gen_price_override,
    "pu_sourced_edit_more": pu_sourced_edit_more,
}


def purchase_sourced_edit_cases() -> list[CaseSpec]:
    tags = frozenset((
        "new:purchase_order", "w:purchase_order", "new:arrival", "w:arrival", "new:purchase_return",
        "w:purchase_return", "new:purchase_in", "w:purchase_in", "new:purchase_invoice", "w:purchase_invoice", "stock",
    ))
    routes = (_CREATE, _GEN, _UPD, _VERIFY, _DELETE)
    return [
        CaseSpec(
            CASE_GEN_PRICE,
            "采购生单单价与税率覆盖：到货单、到货/订单入库单、采购发票覆盖单价税率，冲突与普票税率 400",
            (), (Step("custom", sql_name="pu_gen_price_override", id_from="none"),),
            True, optional=True, tags=tags, routes=routes,
        ),
        CaseSpec(
            CASE_EDIT_MORE,
            "采购及有来源入库修改：改价、加量、新增来源行与超来源剩余 409，核对来源累计数回写",
            (), (Step("custom", sql_name="pu_sourced_edit_more", id_from="none"),),
            True, optional=True, tags=tags, routes=routes,
        ),
    ]
