"""采购发票的多张入库单合并、参照采购订单、无来源新增，以及到货单生单的自定义项（第一级，自建自删）。

仓库、供应商、部门、存货、采购类型同采购手工结算的挑单；入库单按采购选项「普通业务必有订单」（bPTHavePO）参照订单或无来源新建。
purchase-invoice-multi：两张已审核入库单各 1 个 → sources 合并成一张发票（表头、表体自定义项按请求）→ 修改时加第三张入库单的行 →
  采购复核 → 应付审核、弃审 → 自动结算 → 删除结算单 → 取消复核 → 删除，三条入库行的累计开票、已结算数量回到 0。
purchase-invoice-swap-line：两张入库单合并开票（不结算）→ 预演加第三张的行 → 删一行并参照同一入库行新增，累计开票不变 → 删除后还原。
purchase-invoice-from-order：订单 3 个 → 蓝字发票 2 个（订单行累计开票 2）→ 红字发票 1 个（累计 1）→ 依次删除，累计回到 0。
purchase-invoice-create-free：必有订单打开时蓝字 409（消息带选项名）、红字照常新建；选项关闭（打开的临时关掉后写回）时蓝字本币、外币各一张，
  本币金额 = 原币 × 汇率，复核、取消复核、删除。账套未启用采购管理记 N/A。
purchase-invoice-not-started：账套未启用采购管理时无来源新增 409；已启用记 N/A。
arrival-defines：订单带自定义项 → 到货单缺省复制 → 第二张按请求的值覆盖，删除后还原。
步骤 kind 为 "custom"，sql_name 是操作名（PU_INVOICE_MORE_OPS 并入 ops_run）。挑不到数据记 N/A。
"""

from __future__ import annotations

from datetime import datetime
from itertools import count

from co.e2e.account_values import fx_currency, tax_rate
from co.e2e.casespec import pu_invoice_more_sql as q
from co.e2e.casespec import pu_settle_manual_sql as sm_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.openings_pu_sql import pu_start_sql
from co.e2e.casespec.pu_settle_manual import _expect, _gen_body, _line_id, _order, _purchase_in, _rd_qty, _seed, _Seed, _state
from co.e2e.casespec.stock_binned import with_havepo_off
from co.e2e.casespec.stock_plus import _dec, _doc_id, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import havepo_sql

KIND = "purchase_invoice"
_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_UPDATE = "/v1/vouchers/update"
_DELETE = "/v1/vouchers/delete"
_LOAD = "/v1/vouchers/load"
_FX_RATE = 7.1
_SERIAL = count(1)


def _plain_seed(run: _Run) -> _Seed:
    # 不结算的用例不要求以前各月采购已结账。
    parts = run.pick(sm_sql.pick_sql(), 5)
    if parts is None:
        raise _NotApplicable("测试账套挑不到有结存的外购存货")
    return _Seed(parts, run.cell(havepo_sql()) == "1")


def _head(run: _Run, **more: object) -> dict:
    code = "PM" + datetime.now().strftime("%m%d%H%M%S") + f"{next(_SERIAL):03d}"
    return {"cPBVCode": code, "cPBVBillType": "01", "dPBVDate": run.env.today, **more}


def _invoice(run: _Run, doc: int) -> list[str]:
    return _state(run, q.invoice_sql(doc), q.INVOICE_COLS, "采购发票")


def _shape(run: _Run, doc: int, want: tuple[str, int, int, int]) -> list[str]:
    """核对红字标志、行数、数量合计、带来源的行数和本币金额；返回回读的列。"""
    got = _invoice(run, doc)
    shape = (got[0], int(got[1]), int(_dec(got[2])), int(got[4]))
    _expect(shape == want, f"发票（红字、行数、数量、有来源行数）为 {shape}，应为 {want}")
    _expect(_dec(got[3]) == 0, f"本币价税合计与原币 × 汇率相差 {got[3]}")
    return got


def _action(run: _Run, doc: int, action: str) -> None:
    run.ok(_VERIFY, {"type": KIND, "id": doc, "action": action}, "采购发票 " + action)


def _billed(run: _Run, lines: list[int]) -> list[int]:
    return [int(_dec(run.cell(q.billed_sql(line)))) for line in lines]


# ---- 多张入库单 ----


def _multi_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    ins = [_purchase_in(run, seed, 1) for _ in range(3)]
    lines = [line for _doc, line in ins]
    sources = [{"id": doc, "lines": [{"source_line_id": line, "quantity": 1}]} for doc, line in ins[:2]]
    sources[0]["lines"][0]["cdefine22"] = "文本B"
    payload = run.ok(_GEN, {"type": KIND, "head": _head(run, cdefine1="文本A"), "sources": sources}, "合并两张入库单生成采购发票")
    pbv = _doc_id(payload)
    run.drop(KIND, pbv)
    _expect(payload.get("source_ids") == [doc for doc, _line in ins[:2]], f"source_ids 不符：{payload.get('source_ids')}")
    got = _shape(run, pbv, ("0", 2, 2, 2))
    _expect(got[5:] == ["文本A", "文本B"], f"自定义项为 {got[5:]}")
    add = {"op": "add", "source_line_id": lines[2], "ipbvquantity": 1}
    run.ok(_UPDATE, {"type": KIND, "id": pbv, "lines": [add]}, "加第三张入库单的行")
    _shape(run, pbv, ("0", 3, 3, 3))
    _expect(_billed(run, lines) == [1, 1, 1], "三条入库行的累计开票数量应各为 1")
    for action in ("verify", "arap_verify", "arap_unverify"):
        _action(run, pbv, action)
    run.unverify(KIND, pbv)
    psv = run.made(_GEN, {"type": "purchase_settle", "source_type": KIND, "id": pbv, "head": {"settle_date": run.env.today}}, "采购结算")
    run.drop("purchase_settle", psv)
    _expect([_rd_qty(run, line) for line in lines] == [1, 1, 1], "三条入库行的已结算数量应各为 1")
    run.settle(3)
    _expect([_rd_qty(run, line) for line in lines] == [0, 0, 0], "删除结算单后已结算数量没有回到 0")
    _expect(_billed(run, lines) == [0, 0, 0], "删除发票后累计开票数量没有回到 0")
    return "PASS", f"发票 {pbv} 合并三张入库单，复核、应付审核、结算、删除后还原"


# ---- 换行：删一行再参照同一入库行 ----


def _swap_body(run: _Run) -> tuple[str, str]:
    seed = _plain_seed(run)
    ins = [_purchase_in(run, seed, 1) for _ in range(3)]
    lines = [line for _doc, line in ins]
    sources = [{"id": doc, "lines": [{"source_line_id": line, "quantity": 1}]} for doc, line in ins[:2]]
    pbv = run.made(_GEN, {"type": KIND, "head": _head(run), "sources": sources}, "合并两张入库单生成采购发票")
    run.drop(KIND, pbv)
    add = {"op": "add", "source_line_id": lines[2], "ipbvquantity": 1}
    seen = run.ok(_UPDATE, {"type": KIND, "id": pbv, "dry_run": True, "lines": [add]}, "预演加第三张入库单的行")
    docs = [(one.get("type"), one.get("id")) for one in seen.get("docs") or []]
    _expect(("purchase_in", ins[2][0]) in docs, f"预演没有列出新引入的入库单：{docs}")
    old = _line_id(run.cell(q.invoice_line_sql(pbv, lines[0])), "发票行")
    swap = [{"op": "delete", "line_id": old}, {**add, "source_line_id": lines[0]}]
    run.ok(_UPDATE, {"type": KIND, "id": pbv, "lines": swap}, "删一行并参照同一入库行新增")
    _shape(run, pbv, ("0", 2, 2, 2))
    _expect(_billed(run, lines) == [1, 1, 0], "换行后累计开票数量应不变")
    run.settle(1)
    _expect(_billed(run, lines) == [0, 0, 0], "删除发票后累计开票数量没有回到 0")
    return "PASS", f"发票 {pbv}：开满的入库行删掉再参照，累计开票不变，删除后还原"


# ---- 参照采购订单 ----


def _from_order_body(run: _Run) -> tuple[str, str]:
    po, line = _order(run, _plain_seed(run), 3)
    docs = []
    for red, qty, total in ((False, 2, 2), (True, 1, 1)):
        head = _head(run, red=True) if red else _head(run)
        doc = run.made(_GEN, dict(_gen_body(KIND, po, line, qty, head), source_type="purchase_order"), "参照采购订单生成采购发票")
        run.drop(KIND, doc)
        docs.append(doc)
        _shape(run, doc, ("1", 1, -qty, 1) if red else ("0", 1, qty, 1))
        got = int(_dec(run.cell(q.order_billed_sql(line))))
        _expect(got == total, f"订单行累计开票数量 {got}，应为 {total}")
    run.settle(2)
    _expect(_dec(run.cell(q.order_billed_sql(line))) == 0, "删除发票后订单行累计开票数量没有回到 0")
    return "PASS", f"蓝字 {docs[0]}、红字 {docs[1]}：订单行累计开票随之变化，删除后还原"


# ---- 无来源新增 ----


def _free_request(run: _Run, seed: _Seed, **more: object) -> dict:
    head = _head(run, cvencode=seed.ven, cdepcode=seed.dep, cptcode=seed.ptype, **more)
    line = {"cinvcode": seed.inv, "ipbvquantity": 2, "ioricost": 3, "itaxrate": tax_rate(run.env.bag), "cbmemo": "文本A"}
    return {"type": KIND, "head": head, "lines": [line]}


def _free_cycle(run: _Run, body: dict, red: bool) -> int:
    """新建 → 核对 → 复核 → 取消复核 → 删除 → 读取 404。"""
    doc = run.made(_CREATE, body, "无来源新增采购发票")
    run.drop(KIND, doc)
    _shape(run, doc, ("1", 1, -2, 0) if red else ("0", 1, 2, 0))
    _action(run, doc, "verify")
    run.unverify(KIND, doc)
    run.settle(2)
    status, _payload = run.send(_LOAD, {"type": KIND, "id": doc})
    _expect(status == 404, "删除后仍能读取")
    return doc


def _free_blue(run: _Run, seed: _Seed) -> tuple[str, str]:
    doc = _free_cycle(run, _free_request(run, seed), False)
    currency = fx_currency(run.env.bag)
    if not currency:
        return "PASS", f"蓝字 {doc}，账套没有外币"
    fx = _free_cycle(run, _free_request(run, seed, cexch_name=currency, cexchrate=_FX_RATE), False)
    return "PASS", f"蓝字 {doc}、外币 {fx}"


def _not_started_body(run: _Run) -> tuple[str, str]:
    if run.cell(pu_start_sql()):
        raise _NotApplicable("账套已启用采购管理")
    status, payload = run.send(_CREATE, _free_request(run, _plain_seed(run), red=True))
    if status == 200 and _doc_id(payload):
        run.drop(KIND, _doc_id(payload))
    ok = status == 409 and payload.get("code") == "state_mismatch" and "未启用采购管理" in str(payload.get("message"))
    if not ok:
        raise _Fail(f"账套未启用采购管理时应 409，实际 {status} {payload.get('message')}"[:240])
    return "PASS", "账套未启用采购管理：新增采购发票 409"


def _free_body(run: _Run) -> tuple[str, str]:
    if not run.cell(pu_start_sql()):
        raise _NotApplicable("账套未启用采购管理")
    seed = _plain_seed(run)
    if seed.havepo:
        status, payload = run.send(_CREATE, _free_request(run, seed))
        if status == 200 and _doc_id(payload):
            run.drop(KIND, _doc_id(payload))
        ok = status == 409 and payload.get("code") == "state_mismatch" and "PU.bPTHavePO" in str(payload.get("message"))
        if not ok:
            raise _Fail(f"必有订单打开时蓝字应 409 并带选项名，实际 {status} {payload.get('message')}"[:240])
    red = _free_cycle(run, _free_request(run, seed, red=True), True)
    verdict, note = with_havepo_off(run, lambda: _free_blue(run, seed))
    return verdict, f"红字 {red}；{note}"


# ---- 到货单自定义项 ----


def _arrival_body(run: _Run) -> tuple[str, str]:
    seed = _plain_seed(run)
    po, line = _order(run, seed, 2, {"cDefine1": "文本A"}, {"cDefine22": "文本B"})
    own = {"cWhCode": seed.wh, "cdefine1": "DEMO-001", "cMemo": "文本C"}
    tries = (({"cWhCode": seed.wh}, {}, "文本A", "文本B"), (own, {"cdefine22": "DEMO-002"}, "DEMO-001", "DEMO-002"))
    for head, more, define1, define22 in tries:
        body = _gen_body("arrival", po, line, 1, head)
        body["lines"][0].update(more)
        doc = run.made(_GEN, body, "参照采购订单生成到货单")
        run.drop("arrival", doc)
        got = _state(run, q.arrival_sql(doc), q.ARRIVAL_COLS, "到货单")
        _expect((got[0], got[2]) == (define1, define22), f"到货单自定义项为 {got[0]} / {got[2]}，应为 {define1} / {define22}")
        _expect("cMemo" not in head or got[1] == head["cMemo"], f"到货单备注为 {got[1]}")
    return "PASS", "到货单缺省取订单的自定义项，请求给的优先"


def pu_invoice_multi(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _multi_body)


def pu_invoice_swap(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _swap_body)


def pu_invoice_from_order(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _from_order_body)


def pu_invoice_free(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _free_body)


def pu_invoice_not_started(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _not_started_body)


def pu_arrival_defines(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _arrival_body)


PU_INVOICE_MORE_OPS = {
    "pu_invoice_multi": pu_invoice_multi,
    "pu_invoice_swap": pu_invoice_swap,
    "pu_invoice_from_order": pu_invoice_from_order,
    "pu_invoice_free": pu_invoice_free,
    "pu_invoice_not_started": pu_invoice_not_started,
    "pu_arrival_defines": pu_arrival_defines,
}
_ORDER = ("new:purchase_order", "w:purchase_order")
_INVOICE = ("new:purchase_invoice", "w:purchase_invoice")
_IN = ("new:purchase_in", "w:purchase_in", "stock")
_SETTLE = ("new:purchase_settle", "w:purchase_settle", "opening:pu")
_ARRIVAL = ("new:arrival", "new:purchase_return", "w:arrival")


def pu_invoice_more_cases() -> list[CaseSpec]:
    rows = (
        ("purchase-invoice-multi", "采购发票：合并多张入库单、修改时加行、复核、应付审核、结算、删除后还原", "pu_invoice_multi",
         _ORDER + _IN + _INVOICE + _SETTLE, (_CREATE, _GEN, _VERIFY, _UPDATE, _DELETE)),
        ("purchase-invoice-swap-line", "采购发票：合并两张入库单，同一次修改里删一行再参照同一入库行，预演列出新来源", "pu_invoice_swap",
         _ORDER + _IN + _INVOICE, (_CREATE, _GEN, _VERIFY, _UPDATE, _DELETE)),
        ("purchase-invoice-from-order", "采购发票：参照采购订单生成蓝字、红字，订单行累计开票随之变化，删除后还原", "pu_invoice_from_order",
         _ORDER + _INVOICE, (_CREATE, _GEN, _VERIFY, _DELETE)),
        ("purchase-invoice-create-free", "采购发票无来源新增：必有订单只拦蓝字，红字、蓝字、外币新建到删除", "pu_invoice_free",
         ("opt:havepo", "opt:bPTHavePO") + _INVOICE, (_CREATE, _VERIFY, _DELETE, _LOAD)),
        ("purchase-invoice-not-started", "采购发票：账套未启用采购管理时无来源新增 409", "pu_invoice_not_started",
         _INVOICE, (_CREATE,)),
        ("arrival-defines", "到货单生单：自定义项缺省取采购订单，请求给的优先", "pu_arrival_defines",
         _ORDER + _ARRIVAL, (_CREATE, _GEN, _VERIFY, _DELETE)),
    )
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, optional=True,
                 tags=frozenset(tags), routes=routes)
        for name, title, op, tags, routes in rows
    ]
