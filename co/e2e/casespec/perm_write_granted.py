"""写入前的功能权限检查放行持有 U8 功能权限的普通操作员（perm-write-gate-granted）。

前提（用例只读取、不授予）：受限操作员不是账套主管，持有下列功能号，不持有发货单新增；桥的 writePermission 是
enforce。任一不满足记 N/A。
  销售订单新增 / 审核 / 弃审 / 删除 SA03010101 / SA03010103 / SA03010113 / SA03010116，
  采购订单新增 / 审核 / 弃审 / 删除 PU0302 / PU0303 / PU0305 / PU0318，发运方式新增 AS006，批次档案修改 AS703E。
步骤：受限操作员新增、审核、弃审、删除销售订单和采购订单各一张（账套操作员兜底删除）；发运方式新增、批次档案修改
预演 200；参照生成发货单仍 403。
"""

from __future__ import annotations

from datetime import date, timedelta

from co.e2e.account_values import home_currency, home_fields, tax_rate
from co.e2e.cases import Operator
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.perm_check_io import call_as
from co.e2e.casespec.perm_write import _archive_asks, _restricted
from co.e2e.casespec.perm_write_gate import NOT_ENFORCED, _ask, refusal
from co.e2e.casespec.sale_out_lines_sql import plain_pick_sql
from co.e2e.casespec.stock_plus import _doc_id, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import red_pin_sql, safe_lot

_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_GEN = "/v1/vouchers/generate"
_ARC_CREATE = "/v1/archives/create"
_ARC_UPDATE = "/v1/archives/update"
_SNAP = "/v1/perm/snapshot"
_MEMO = "CO桥回归"
_NO_DOC = 2147480000
GRANTED = ("SA03010101", "SA03010103", "SA03010113", "SA03010116",
           "PU0302", "PU0303", "PU0305", "PU0318", "AS006", "AS703E")
UNGRANTED = "SA03020101"


def rights_problem(functions: set[str]) -> str:
    """功能号不满足前提时返回原因。"""
    missing = [code for code in GRANTED if code not in functions]
    if missing:
        return f"受限操作员没有功能权限 {'、'.join(missing)}（由 U8 系统管理授予后运行）"
    if UNGRANTED in functions:
        return f"受限操作员持有发货单新增 {UNGRANTED}，无法核对缺权限的拒绝"
    return ""


def _holder(run: _Run) -> Operator:
    op, snap = _restricted(run)
    problem = rights_problem(set(snap.get("functions") or []))
    if problem:
        raise _NotApplicable(problem)
    # 发货单生单的 lines 必填：缺了在闸门之前就是 400。
    lines = [{"source_line_id": _NO_DOC, "quantity": 1}]
    status, code, message = _ask(run.env, op, _GEN, {"type": "dispatch", "id": _NO_DOC, "lines": lines})
    if not refusal(status, code, message, (UNGRANTED,)):
        return op
    if (status, code) == (404, "not_found"):  # 越过了闸门，走到来源单据不存在
        raise _NotApplicable(NOT_ENFORCED)
    raise _Fail(f"缺发货单新增权限的生单应 403（enforce）或 404，实际 {status} {code} {message}"[:240])


def _sent(run: _Run, op: Operator, route: str, body: dict, what: str) -> dict:
    status, payload = call_as(run.env, op, route, body)
    if status != 200:
        raise _Fail(f"受限操作员{what}应 200，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])
    return payload


def _cycle(run: _Run, op: Operator, kind: str, doc_body: dict) -> int:
    doc = _doc_id(_sent(run, op, _CREATE, {"type": kind, **doc_body}, f"新增 {kind}"))
    if doc == 0:
        raise _Fail(f"新增 {kind} 的响应没有单据 id")
    ref = {"type": kind, "id": doc}
    run.drop(kind, doc)
    _sent(run, op, _VERIFY, {**ref, "action": "verify"}, f"审核 {kind}")
    run.unverify(kind, doc)
    _sent(run, op, _VERIFY, {**ref, "action": "unverify"}, f"弃审 {kind}")
    run.undo.pop()
    _sent(run, op, _DELETE, ref, f"删除 {kind}")
    run.undo.pop()
    return doc


def _sale_body(run: _Run) -> dict:
    parts = run.pick(plain_pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套挑不到不管货位仓库里可用量 >= 4 的可销售简单存货")
    cus, st, dep, person, inv = (safe_lot(part) for part in parts[:5])
    head = {"cCusCode": cus, "cSTCode": st, "cDepCode": dep, "cPersonCode": person, "cBusType": "普通销售",
            **home_fields(run.env.bag), "dDate": run.env.today, "cMemo": _MEMO}
    pre = (date.fromisoformat(run.env.today) + timedelta(days=3)).isoformat()
    line = {"cInvCode": inv, "iQuantity": 1, "iTaxUnitPrice": 1, "iTaxRate": tax_rate(run.env.bag), "dPreDate": pre}
    return {"head": head, "lines": [line]}


def _purchase_body(run: _Run) -> dict:
    parts = run.pick(red_pin_sql(), 5)
    if parts is None:
        raise _NotApplicable("账套挑不到有结存的外购存货")
    _wh, ven, dep, inv, ptype = (safe_lot(part) for part in parts)
    head = {"cVenCode": ven, "cDepCode": dep, "cPTCode": ptype, "cBusType": "普通采购",
            "cexch_name": home_currency(run.env.bag), "nflat": 1, "iTaxRate": tax_rate(run.env.bag),
            "dPODate": run.env.today, "cMemo": _MEMO}
    line = {"cInvCode": inv, "iQuantity": 1, "iUnitPrice": 1, "iPerTaxRate": tax_rate(run.env.bag)}
    return {"head": head, "lines": [line]}


def _granted_body(run: _Run) -> tuple[str, str]:
    op = _holder(run)
    asks = _archive_asks(run)
    if asks is None:
        return "N/A", "账套没有可改的批次档案或空闲的发运方式编码"
    bodies = (("sale_order", _sale_body(run)), ("purchase_order", _purchase_body(run)))
    for kind, body in bodies:
        _cycle(run, op, kind, body)
    for route, body, what in ((_ARC_CREATE, asks[0], "发运方式新增预演"), (_ARC_UPDATE, asks[1], "批次档案修改预演")):
        _sent(run, op, route, {**body, "dry_run": True}, what)
    return "PASS", f"持有功能权限的普通操作员：销售订单、采购订单新增到删除和两项档案预演 200；缺 {UNGRANTED} 的生单 403"


PERM_WRITE_GRANTED_OPS = {"perm_write_gate_granted": lambda env, spec, _step: _guard(env, spec, _granted_body)}


def perm_write_granted_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="perm_write_gate_granted", id_from="none")
    tags = frozenset(("perm", "new:sale_order", "w:sale_order", "new:purchase_order", "w:purchase_order",
                      "arc:shipping_choice", "arc-read:batch_property"))
    return [CaseSpec("perm-write-gate-granted", "持有功能权限的普通操作员通过写入前检查，缺权限的仍 403",
                     (), (step,), True, optional=True, tags=tags,
                     routes=(_CREATE, _VERIFY, _DELETE, _GEN, _ARC_CREATE, _ARC_UPDATE, _SNAP))]
