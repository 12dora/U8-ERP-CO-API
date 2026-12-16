"""已审核单据变更（vouchers/change）：发货单、销售订单、采购订单。全程自建自删，变更后单据仍已审核、表头有变更人。

dispatch-change-qty-up：订单 3 个 → 审核 → 参照生成发货单 2 个 → 审核 → 变更数量 3（带 reason）→ 200，发货单 3 个、
  仍已审核、有变更人、变更原因落库，订单累计发货 3。
dispatch-change-below-out：订单 2 → 发货单 2（审核）→ 生成销售出库单 2 → 变更发货单数量 1 → 409 u8_rejected（U8 的
  「数量小于已经出库数量」），发货单不变。
sale-order-change-qty：订单 2 → 审核 → 变更数量 3 → 200，仍已审核、有变更人。
sale-order-change-below-shipped：订单 2 → 审核 → 发货单 2 → 变更订单数量 1 → 409（U8 的「数量小于已经发货数量」），订单不变。
purchase-order-change-qty：采购订单 2 → 审核 → 变更数量 3 → 200，仍已审核、有变更人。
purchase-order-change-below-arrived：采购订单 3 → 审核 → 到货单 2（审核）→ 变更订单数量 1 → 409 state_mismatch
  （桥的数量下限，U8 不查），订单不变。
voucher-change-unverified：未审核的销售订单变更 → 409 state_mismatch「单据未审核，请用修改」，订单不变。
清理按建的倒序（stock_plus._guard）。挑不到数据记 N/A。步骤 kind 为 "custom"（VOUCHER_CHANGE_OPS 并入 ops_run）。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal

from co.e2e.casespec import voucher_change_sql as q
from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_arrival_in import _seed
from co.e2e.casespec.pu_settle_manual import _gen_body, _made_verified, _order
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dec, _dispatch, _Fail, _guard, _Run, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import po_line_sql, safe_lot, so_line_sql

_CHANGE = "/v1/vouchers/change"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_GEN = "/v1/vouchers/generate"
_DELETE = "/v1/vouchers/delete"
_REASON = "CO桥回归变更"
_NO_DATA = "账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货"


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _state(run: _Run, kind: str, doc: int) -> tuple[Decimal, str, str, str]:
    parts = run.pick(q.state_sql(kind, str(doc)), q.STATE_COLS)
    if parts is None:
        raise _Fail(f"回读不到 {kind} {doc}")
    return _dec(parts[0]), parts[1], parts[2], parts[3]


def _change(run: _Run, kind: str, doc: int, line: str, qty: int) -> tuple[int, dict]:
    return run.send(_CHANGE, _ask(kind, doc, line, qty))


def _ask(kind: str, doc: int, line: str, qty: int) -> dict:
    return {"type": kind, "id": doc, "lines": [{"op": "update", "line_id": int(line), "iQuantity": qty}]}


def _changed(run: _Run, kind: str, doc: int, qty: int, reason: str = "") -> None:
    """变更成功后：数量、仍已审核、有变更人、变更原因（发货单）。"""
    got = _state(run, kind, doc)
    want = (Decimal(qty), "1", "1", reason)
    if got != want:
        raise _Fail(f"{kind} {doc} 变更后 数量|已审核|有变更人|变更原因 应为 {want}，实际 {got}")


def _unchanged(run: _Run, kind: str, doc: int, qty: int) -> None:
    got = _state(run, kind, doc)
    if got[:3] != (Decimal(qty), "1", "0"):
        raise _Fail(f"{kind} {doc} 被拒后应不变（数量 {qty}、已审核、无变更人），实际 {got}")


def _refused(status: int, payload: dict, code: str, word: str, what: str) -> None:
    if status != 409 or payload.get("code") != code or word not in str(payload.get("message") or ""):
        raise _Fail(f"{what}应 409 {code}（含「{word}」），实际 {_brief(status, payload)}")


def _sale_parts(run: _Run) -> list[str] | None:
    return run.pick(pick_sql(), 6)


# ---- 发货单 ----


def _dl_up_body(run: _Run) -> tuple[str, str]:
    parts = _sale_parts(run)
    if parts is None:
        return "N/A", _NO_DATA
    so = _sale_order(run, parts, 3)
    dl, line = _dispatch(run, so, safe_lot(parts[5]), 2, "")
    status, payload = run.send(_CHANGE, {**_ask("dispatch", dl, line, 3), "reason": _REASON})
    if status != 200:
        raise _Fail(f"变更发货单数量应 200，实际 {_brief(status, payload)}")
    _changed(run, "dispatch", dl, 3, _REASON)
    fh = _dec(run.cell(q.fh_sql(str(so))))
    if fh != Decimal(3):
        raise _Fail(f"订单累计发货应为 3，实际 {fh}")
    return "PASS", f"发货单 {dl} 已审核 2→3：仍已审核、有变更人和原因，订单 {so} 累计发货 3"


def _dl_out_body(run: _Run) -> tuple[str, str]:
    parts = _sale_parts(run)
    if parts is None:
        return "N/A", _NO_DATA
    so = _sale_order(run, parts, 2)
    dl, line = _dispatch(run, so, safe_lot(parts[5]), 2, "")
    _sale_out(run, dl, line, [(2, "", "")])
    status, payload = _change(run, "dispatch", dl, line, 1)
    _refused(status, payload, "u8_rejected", "出库", "低于已出库数量的变更")
    _unchanged(run, "dispatch", dl, 2)
    return "PASS", f"发货单 {dl} 已出库 2，变更为 1：{_brief(status, payload)}"


# ---- 销售订单 ----


def _so_qty_body(run: _Run) -> tuple[str, str]:
    parts = _sale_parts(run)
    if parts is None:
        return "N/A", _NO_DATA
    so = _sale_order(run, parts, 2)
    status, payload = _change(run, "sale_order", so, run.cell(so_line_sql(str(so))), 3)
    if status != 200:
        raise _Fail(f"变更销售订单数量应 200，实际 {_brief(status, payload)}")
    _changed(run, "sale_order", so, 3)
    return "PASS", f"销售订单 {so} 已审核 2→3：仍已审核、有变更人"


def _so_shipped_body(run: _Run) -> tuple[str, str]:
    parts = _sale_parts(run)
    if parts is None:
        return "N/A", _NO_DATA
    so = _sale_order(run, parts, 2)
    _dispatch(run, so, safe_lot(parts[5]), 2, "")
    status, payload = _change(run, "sale_order", so, run.cell(so_line_sql(str(so))), 1)
    _refused(status, payload, "u8_rejected", "发货", "低于已发货数量的变更")
    _unchanged(run, "sale_order", so, 2)
    return "PASS", f"销售订单 {so} 已发货 2，变更为 1：{_brief(status, payload)}"


def _unverified_body(run: _Run) -> tuple[str, str]:
    parts = _sale_parts(run)
    if parts is None:
        return "N/A", _NO_DATA
    so = _sale_order(run, parts, 2)
    run.settle(1)  # 弃审：变更只收已审核的单据
    status, payload = _change(run, "sale_order", so, run.cell(so_line_sql(str(so))), 3)
    _refused(status, payload, "state_mismatch", "请用修改", "未审核单据的变更")
    got = _state(run, "sale_order", so)
    if got[:3] != (Decimal(2), "0", "0"):
        raise _Fail(f"未审核订单 {so} 被拒后应不变（数量 2、未审核、无变更人），实际 {got}")
    return "PASS", f"未审核销售订单 {so} 变更：{_brief(status, payload)}"


# ---- 采购订单 ----


def _po_qty_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    po, po_line = _order(run, seed, 2)
    status, payload = _change(run, "purchase_order", po, str(po_line), 3)
    if status != 200:
        raise _Fail(f"变更采购订单数量应 200，实际 {_brief(status, payload)}")
    _changed(run, "purchase_order", po, 3)
    return "PASS", f"采购订单 {po} 已审核 2→3：仍已审核、有变更人"


def _po_arrived_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    po, po_line = _order(run, seed, 3)
    _made_verified(run, _GEN, _gen_body("arrival", po, po_line, 2, {"cWhCode": seed.wh}), "参照采购订单生成到货单")
    status, payload = _change(run, "purchase_order", po, str(po_line), 1)
    _refused(status, payload, "state_mismatch", "已到货", "低于已到货数量的变更")
    _unchanged(run, "purchase_order", po, 3)
    if run.cell(po_line_sql(str(po))) != str(po_line):
        raise _Fail(f"采购订单 {po} 的行在被拒后变了")
    return "PASS", f"采购订单 {po} 已到货 2，变更为 1：{_brief(status, payload)}"


# ---- 到货单 ----


def _arr_change_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    po, po_line = _order(run, seed, 6)
    arr = _made_verified(run, _GEN, _gen_body("arrival", po, po_line, 5, {"cWhCode": seed.wh}), "参照采购订单生成到货单")
    arr_line = run.cell(q.arr_line_sql(str(arr)))
    dry_ask = {
        "type": "arrival",
        "id": arr,
        "lines": [{"op": "update", "line_id": int(arr_line), "iQuantity": 6, "iOriTaxCost": 113}],
        "dry_run": True,
    }
    st_dry, p_dry = run.send(_CHANGE, dry_ask)
    if st_dry != 200 or not p_dry.get("dry_run"):
        raise _Fail(f"到货单变更预演应 200 dry_run，实际 {_brief(st_dry, p_dry)}")
    _unchanged(run, "arrival", arr, 5)
    st_ok, p_ok = run.send(_CHANGE, {k: v for k, v in dry_ask.items() if k != "dry_run"})
    if st_ok != 200:
        raise _Fail(f"到货单变更 5→6 应 200，实际 {_brief(st_ok, p_ok)}")
    _changed(run, "arrival", arr, 6)
    if _dec(run.cell(q.po_arr_sql(str(po_line)))) != Decimal(6):
        raise _Fail(f"到货单变更后订单行 {po_line} iArrQTY 应为 6")
    in_body = dict(_gen_body("purchase_in", arr, int(arr_line), 3, {"cWhCode": seed.wh}), source_type="arrival")
    pin = run.made(_GEN, in_body, "参照到货单生成采购入库单")
    run.drop("purchase_in", pin)
    st_low, p_low = _change(run, "arrival", arr, arr_line, 2)
    _refused(st_low, p_low, "state_mismatch", "已入库", "低于下游已入库数量的到货单变更")
    _changed(run, "arrival", arr, 6)
    st_down, p_down = _change(run, "arrival", arr, arr_line, 4)
    if st_down != 200:
        raise _Fail(f"到货单变更 6→4（不低于已入库 3）应 200，实际 {_brief(st_down, p_down)}")
    _changed(run, "arrival", arr, 4)
    if _dec(run.cell(q.po_arr_sql(str(po_line)))) != Decimal(4):
        raise _Fail(f"到货单减量后订单行 {po_line} iArrQTY 应为 4")
    return "PASS", f"到货单 {arr} 已审核变更：预演回滚、5→6 改价回写 iArrQTY=6、已入库 3 降到 2 拒 409、降到 4 成功"


# ---- 接线 ----


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run_case(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_case


VOUCHER_CHANGE_OPS = {
    "vc_dispatch_up": _op(_dl_up_body),
    "vc_dispatch_out": _op(_dl_out_body),
    "vc_so_qty": _op(_so_qty_body),
    "vc_so_shipped": _op(_so_shipped_body),
    "vc_unverified": _op(_unverified_body),
    "vc_po_qty": _op(_po_qty_body),
    "vc_po_arrived": _op(_po_arrived_body),
    "vc_arr_change": _op(_arr_change_body),
}
_SALE_ROUTES = (_CREATE, _VERIFY, _GEN, _CHANGE, _DELETE)
_PU_TAGS = frozenset(("new:purchase_order", "w:purchase_order", "new:arrival", "w:arrival", "new:purchase_return"))
_ARR_CHG_TAGS = _PU_TAGS | frozenset(("new:purchase_in", "w:purchase_in"))


def _case(name: str, title: str, op: str, tags: frozenset[str]) -> CaseSpec:
    step = Step("custom", sql_name=op, id_from="none")
    return CaseSpec(name, title, (), (step,), True, tags=tags, routes=_SALE_ROUTES)


def voucher_change_cases() -> list[CaseSpec]:
    # 销售链自建订单、发货单、出库单（占可用量，标签同 dispatch_add）；采购链建订单、到货单。
    return [
        _case("dispatch-change-qty-up", "已审核发货单变更增加数量：仍已审核、有变更人和原因，订单累计发货随之增加",
              "vc_dispatch_up", _SALE_TAGS),
        _case("dispatch-change-below-out", "已审核发货单变更为低于已出库数量：409 u8_rejected（U8 的文字），发货单不变",
              "vc_dispatch_out", _SALE_TAGS),
        _case("sale-order-change-qty", "已审核销售订单变更数量：仍已审核、有变更人", "vc_so_qty", _SALE_TAGS),
        _case("sale-order-change-below-shipped", "已审核销售订单变更为低于已发货数量：409，订单不变",
              "vc_so_shipped", _SALE_TAGS),
        _case("purchase-order-change-qty", "已审核采购订单变更数量：仍已审核、有变更人", "vc_po_qty", _PU_TAGS),
        _case("purchase-order-change-below-arrived", "已审核采购订单变更为低于已到货数量：409 state_mismatch（桥核对），订单不变",
              "vc_po_arrived", _PU_TAGS),
        _case("arrival-change", "已审核到货单变更：预演回滚、加量改价回写订单 iArrQTY、低于已入库 409、高于已入库减量成功",
              "vc_arr_change", _ARR_CHG_TAGS),
        _case("voucher-change-unverified", "未审核单据变更：409 state_mismatch 请用修改，单据不变",
              "vc_unverified", _SALE_TAGS),
    ]
