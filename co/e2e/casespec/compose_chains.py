"""CRM 组合写入链路用例（正例 + 负例，E1 §Q3 当前可组合的 8 条链路，共 16 条用例）。

复用既有正文构造器（bodies.sale_body / other_out_body、edit_close_gen_bodies.dispatch_gen / invoice_gen）与 needs 挑单：
1. order：create sale_order → verify sale_order（$ref）
2. dispatch：generate dispatch → verify dispatch（$ref；W1 订单+发货单中当前可组合的发货生单审核段）
3. invoice：generate sale_invoice → verify sale_invoice（$ref）
4. invoice_undo：unverify sale_invoice → delete sale_invoice
5. order_void：unverify sale_order → delete sale_order
6. dispatch_void：unverify dispatch → delete dispatch
7. dispatch_audit：update dispatch head → verify dispatch
8. sample_out：create other_out → verify other_out（$ref）

正例中会保留新建单据的链路（order / dispatch / invoice / dispatch_audit / sample_out）拆成两步：
步骤 1 提交并做 SQL 状态断言、登记 parity；runner.walk 在步骤 1 结束后执行 vouchers/parity 核对；
步骤 2 清理单据并校验无残留（若步骤 1 后 parity 失败，由 COMPOSE_CHAIN_CLEANUP 补偿清理）。
负例均执行两轮 [chain, compose/fail]：核对 written_tables 含主表并做受控表校验和前后比对。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal
from typing import Any, NamedTuple

from co.client.u8co_errors import U8CoError
from co.e2e.casespec import parity
from co.e2e.casespec.assertutil import first_cell, judge_verifier
from co.e2e.casespec.bodies import other_out_body, sale_body
from co.e2e.casespec.compose_chains_proof import (
    ChainFail as _ChainFail,
    DELETE_ROUTE as _DELETE,
    VERIFY_ROUTE as _VERIFY,
    assert_neg_fail as _assert_neg_fail,
    assert_ok as _assert_ok,
    brief as _brief,
    cleanup_doc as _cleanup_doc,
    compensate_chain as _compensate_chain,
    compose_call as _compose,
    finish as _finish,
    is_stale_refuse as _is_stale_refuse,
    prove_neg as _prove_neg_with,
    prove_pass2 as _prove_pass2_with,
    run_cleanup_step as _run_cleanup_with,
    setup_doc as _setup_doc,
    stash_cleanup as _stash_cleanup,
    step_id as _step_id,
    undo_steps as _undo_steps,
)
from co.e2e.casespec.compose_chains_sql import count_after_sql, dispatch_memo_sql, doc_exists_sql, max_id_sql
from co.e2e.casespec.edit_close_gen_bodies import dispatch_gen, invoice_gen
from co.e2e.casespec.env import Env
from co.e2e.casespec.flow_read_sql import flow_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sql_shape import read_sql
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.compose_checksum import SqlExec
from co.e2e.compose_registry import COMPOSE_ROUTE, FAIL_PATH

_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_UPDATE = "/v1/vouchers/update"
_AUDIT_MEMO = "CO组合审核"
_AUDIT_NEG_MEMO = "CO组合审核回滚"


class _CreateChain(NamedTuple):
    kind: str
    read_key: str
    builder: Callable[[Env], dict[str, Any]]


class _VoidChain(NamedTuple):
    kind: str
    read_key: str


class _InvCtx(NamedTuple):
    inv_id: int
    src: str
    before_settle: Decimal
    setup_settle: Decimal
    before_exists: str


_ORDER = _CreateChain("sale_order", "sale", sale_body)
_SAMPLE = _CreateChain("other_out", "rd09", other_out_body)
_ORDER_VOID = _VoidChain("sale_order", "sale")
_DISP_VOID = _VoidChain("dispatch", "dispatch")


def _sql(env: Env, spec: CaseSpec, query: str) -> str:
    return first_cell(run_guarded(env, query, spec.name)).strip()


def _sql_exec(env: Env, spec: CaseSpec) -> SqlExec:
    return lambda query, label: run_guarded(env, query, f"{spec.name}-{label}")


def _assert_verified(env: Env, spec: CaseSpec, read_key: str, doc_id: int, mode: str) -> None:
    cell = _sql(env, spec, read_sql(read_key, str(doc_id)))
    verdict, detail = judge_verifier(cell, mode, env.operator_name)
    if verdict != "PASS":
        raise _ChainFail(f"{read_key} {doc_id} 审核状态不符：{detail}")


def _assert_zero_after(env: Env, spec: CaseSpec, kind: str, before_max: str) -> None:
    got = _sql(env, spec, count_after_sql(kind, before_max))
    if got != "0|0":
        raise _ChainFail(f"回滚后 {kind} 仍有新增残留（表头|表体）{got}")


def _run_create_verify(env: Env, spec: CaseSpec, chain: _CreateChain, negative: bool) -> tuple[str, str]:
    steps = [
        {"path": "vouchers/create", "as": "doc", "body": chain.builder(env)},
        {"path": "vouchers/verify", "body": {"type": chain.kind, "action": "verify", "id": {"$ref": "doc.id"}}},
    ]
    if negative:
        before_max = _sql(env, spec, max_id_sql(chain.kind))
        _prove_neg_with(env, _sql_exec(env, spec), chain.kind, steps)
        _assert_zero_after(env, spec, chain.kind, before_max)
        return "PASS", f"{chain.kind} 新建+审核回滚无残留"
    return _create_verify_pos(env, spec, chain, steps)


def _create_verify_pos(env: Env, spec: CaseSpec, chain: _CreateChain, steps: list[dict[str, Any]]) -> tuple[str, str]:
    doc_id = 0
    try:
        st, pl = _compose(env, steps)
        _assert_ok(st, pl)
        doc_id = _step_id(pl, 0)
        _assert_verified(env, spec, chain.read_key, doc_id, "verified")
        parity.note_created(env, _CREATE, {"type": chain.kind}, 200, pl["steps"][0]["result"])
        _stash_cleanup(env, chain.kind, doc_id)
        return "PASS", f"{chain.kind} {doc_id} 组合新建并审核通过"
    except (_ChainFail, KeyError, RuntimeError, ValueError, U8CoError) as exc:
        err, _note = _cleanup_doc(env, chain.kind, doc_id, True)
        return _finish(("FAIL", str(exc)[:240]), err)


def _check_so_fh(env: Env, spec: CaseSpec, so_id: str, want: Decimal, label: str) -> None:
    got = Decimal(_sql(env, spec, flow_sql("so_fh", so_id, env.bag)))
    if got != want:
        raise _ChainFail(f"{label}订单已发货数量应为 {want}，实际 {got}")


def _run_dispatch_gen(env: Env, spec: CaseSpec, negative: bool) -> tuple[str, str]:
    so_id = env.bag["so_ship"]
    env.focus = so_id
    before_fh = Decimal(_sql(env, spec, flow_sql("so_fh", so_id, env.bag)))
    steps = [
        {"path": "vouchers/generate", "as": "dl", "body": dispatch_gen(env)},
        {"path": "vouchers/verify", "body": {"type": "dispatch", "action": "verify", "id": {"$ref": "dl.id"}}},
    ]
    if negative:
        before_max = _sql(env, spec, max_id_sql("dispatch"))
        _prove_neg_with(env, _sql_exec(env, spec), "dispatch", steps)
        _assert_zero_after(env, spec, "dispatch", before_max)
        _check_so_fh(env, spec, so_id, before_fh, "回滚后")
        return "PASS", "发货单生单+审核回滚无残留"
    return _dispatch_gen_pos(env, spec, so_id, before_fh, steps)


def _dispatch_gen_pos(env: Env, spec: CaseSpec, so_id: str, before_fh: Decimal, steps: list[dict[str, Any]]) -> tuple[str, str]:
    dl_id = 0
    try:
        st, pl = _compose(env, steps)
        _assert_ok(st, pl)
        dl_id = _step_id(pl, 0)
        _assert_verified(env, spec, "dispatch", dl_id, "verified")
        _check_so_fh(env, spec, so_id, before_fh + 1, "生单后")
        parity.note_created(env, _GEN, {"type": "dispatch"}, 200, pl["steps"][0]["result"])
        _stash_cleanup(env, "dispatch", dl_id, f"strict|{so_id}|{before_fh}")
        return "PASS", f"发货单 {dl_id} 组合生单并审核通过"
    except (_ChainFail, KeyError, RuntimeError, ValueError, U8CoError) as exc:
        err, _note = _cleanup_doc(env, "dispatch", dl_id, True)
        return _finish(("FAIL", str(exc)[:240]), err)


def _prepare_invoice(env: Env, spec: CaseSpec) -> tuple[str, Decimal, Decimal, dict[str, Any]]:
    src = env.bag["inv_src"]
    env.focus = src
    before = Decimal(_sql(env, spec, flow_sql("inv_settle", src, env.bag)))
    qty_text = _sql(env, spec, flow_sql("inv_qty", src, env.bag))
    env.bag["inv_qty"] = qty_text
    return src, before, Decimal(qty_text), invoice_gen(env)


def _run_invoice_gen(env: Env, spec: CaseSpec, negative: bool) -> tuple[str, str]:
    src, before, qty, body = _prepare_invoice(env, spec)
    steps = [
        {"path": "vouchers/generate", "as": "inv", "body": body},
        {"path": "vouchers/verify", "body": {"type": "sale_invoice", "action": "verify", "id": {"$ref": "inv.id"}}},
    ]
    if negative:
        before_max = _sql(env, spec, max_id_sql("sale_invoice"))
        _prove_neg_with(env, _sql_exec(env, spec), "sale_invoice", steps)
        _assert_zero_after(env, spec, "sale_invoice", before_max)
        if Decimal(_sql(env, spec, flow_sql("inv_settle", src, env.bag))) != before:
            raise _ChainFail("回滚后发货单累计开票数量发生变化")
        return "PASS", "销售发票生单+复核回滚无残留"
    return _invoice_gen_pos(env, spec, src, before + qty, steps)


def _invoice_gen_pos(env: Env, spec: CaseSpec, src: str, want_settle: Decimal, steps: list[dict[str, Any]]) -> tuple[str, str]:
    inv_id = 0
    try:
        st, pl = _compose(env, steps)
        _assert_ok(st, pl)
        inv_id = _step_id(pl, 0)
        checker = _sql(env, spec, flow_sql("inv_checker", str(inv_id), env.bag))
        if checker != env.operator_name:
            raise _ChainFail(f"发票 {inv_id} 复核人应为 {env.operator_name}，实际 {checker or '空'}")
        after = Decimal(_sql(env, spec, flow_sql("inv_settle", src, env.bag)))
        if after != want_settle:
            raise _ChainFail(f"发货单累计开票数应为 {want_settle}，实际 {after}")
        parity.note_created(env, _GEN, {"type": "sale_invoice"}, 200, pl["steps"][0]["result"])
        _stash_cleanup(env, "sale_invoice", inv_id, "stale")
        return "PASS", f"销售发票 {inv_id} 组合生单并复核通过"
    except (_ChainFail, KeyError, RuntimeError, ValueError, U8CoError) as exc:
        err, _note = _cleanup_doc(env, "sale_invoice", inv_id, True, allow_stale=True)
        return _finish(("FAIL", str(exc)[:240]), err)


def _assert_invoice_intact(env: Env, spec: CaseSpec, info: _InvCtx, label: str) -> None:
    got_exists = _sql(env, spec, doc_exists_sql("sale_invoice", info.inv_id))
    if got_exists != info.before_exists:
        raise _ChainFail(f"{label}发票表头/表体行数变化：应为 {info.before_exists}，实际 {got_exists}")
    if _sql(env, spec, flow_sql("inv_checker", str(info.inv_id), env.bag)) != env.operator_name:
        raise _ChainFail(f"{label}发票复核状态应保持不变")
    if Decimal(_sql(env, spec, flow_sql("inv_settle", info.src, env.bag))) != info.setup_settle:
        raise _ChainFail(f"{label}发货单累计开票数量发生变化")


def _invoice_undo_neg(env: Env, spec: CaseSpec, info: _InvCtx) -> tuple[str, bool, str]:
    steps = _undo_steps("sale_invoice", info.inv_id)
    st, pl = _compose(env, [*steps, {"path": FAIL_PATH, "body": {}}])
    if _is_stale_refuse(st, pl) and pl.get("rolled_back") is True:
        _assert_invoice_intact(env, spec, info, "残留拒绝回滚后")
        return "N/A", False, f"销售发票 {info.inv_id} 触发 U8 已复核开票数量残留（409 未进入回滚证明）"
    _assert_neg_fail(st, pl)
    _prove_pass2_with(env, _sql_exec(env, spec), "sale_invoice", steps, pl)
    _assert_invoice_intact(env, spec, info, "回滚后")
    return "PASS", False, f"销售发票 {info.inv_id} 撤回回滚无变更"


def _invoice_undo_pos(env: Env, spec: CaseSpec, info: _InvCtx) -> tuple[str, bool, str]:
    st, pl = _compose(env, _undo_steps("sale_invoice", info.inv_id))
    if st == 200 and pl.get("ok") is True:
        if _sql(env, spec, doc_exists_sql("sale_invoice", info.inv_id)) != "0|0":
            raise _ChainFail(f"删除后发票 {info.inv_id} 仍存在")
        if Decimal(_sql(env, spec, flow_sql("inv_settle", info.src, env.bag))) != info.before_settle:
            raise _ChainFail("删除后发货单累计开票数量未回退")
        return "PASS", True, f"销售发票 {info.inv_id} 组合弃复并删除通过"
    if _is_stale_refuse(st, pl) and pl.get("rolled_back") is True:
        _assert_invoice_intact(env, spec, info, "残留拒绝回滚后")
        return "N/A", False, f"销售发票 {info.inv_id} 触发 U8 已复核开票数量残留（409 已整笔回滚，无法验证提交）"
    raise _ChainFail(f"组合撤回失败：{_brief(st, pl)}")


def _run_invoice_undo(env: Env, spec: CaseSpec, negative: bool) -> tuple[str, str]:
    src, before, _qty, body = _prepare_invoice(env, spec)
    inv_id = _setup_doc(env, _GEN, body, "sale_invoice", verify=True)
    deleted = False
    try:
        before_exists = _sql(env, spec, doc_exists_sql("sale_invoice", inv_id))
        setup_settle = Decimal(_sql(env, spec, flow_sql("inv_settle", src, env.bag)))
        info = _InvCtx(inv_id, src, before, setup_settle, before_exists)
        status, deleted, msg = _invoice_undo_neg(env, spec, info) if negative else _invoice_undo_pos(env, spec, info)
        res = (status, msg)
    except (_ChainFail, KeyError, RuntimeError, ValueError, U8CoError) as exc:
        res = ("FAIL", str(exc)[:240])
    err = "" if deleted else _cleanup_doc(env, "sale_invoice", inv_id, True, allow_stale=True)[0]
    return _finish(res, err)


def _void_neg(env: Env, spec: CaseSpec, chain: _VoidChain, doc_id: int) -> tuple[bool, str]:
    before_exists = _sql(env, spec, doc_exists_sql(chain.kind, doc_id))
    _prove_neg_with(env, _sql_exec(env, spec), chain.kind, _undo_steps(chain.kind, doc_id))
    got_exists = _sql(env, spec, doc_exists_sql(chain.kind, doc_id))
    if got_exists != before_exists:
        raise _ChainFail(f"回滚后 {chain.kind} {doc_id} 表头/表体变化：应为 {before_exists}，实际 {got_exists}")
    _assert_verified(env, spec, chain.read_key, doc_id, "verified")
    return False, f"{chain.kind} {doc_id} 弃审+删除回滚无变更"


def _void_pos(env: Env, spec: CaseSpec, chain: _VoidChain, doc_id: int) -> tuple[bool, str]:
    st, pl = _compose(env, _undo_steps(chain.kind, doc_id))
    _assert_ok(st, pl)
    if _sql(env, spec, doc_exists_sql(chain.kind, doc_id)) != "0|0":
        raise _ChainFail(f"组合删除后 {chain.kind} {doc_id} 仍有残留")
    return True, f"{chain.kind} {doc_id} 组合弃审并删除通过"


def _run_void(env: Env, spec: CaseSpec, chain: _VoidChain, negative: bool) -> tuple[str, str]:
    so_id = env.bag.get("so_ship", "")
    before_fh = Decimal(_sql(env, spec, flow_sql("so_fh", so_id, env.bag))) if chain.kind == "dispatch" else Decimal(0)
    if chain.kind == "sale_order":
        doc_id = _setup_doc(env, _CREATE, sale_body(env), chain.kind, verify=True)
    else:
        env.focus = so_id
        doc_id = _setup_doc(env, _GEN, dispatch_gen(env), chain.kind, verify=True)
    deleted = False
    try:
        deleted, msg = _void_neg(env, spec, chain, doc_id) if negative else _void_pos(env, spec, chain, doc_id)
        if chain.kind == "dispatch":
            want = before_fh + 1 if negative else before_fh
            _check_so_fh(env, spec, so_id, want, "回滚后" if negative else "删除后")
        res = ("PASS", msg)
    except (_ChainFail, KeyError, RuntimeError, ValueError, U8CoError) as exc:
        res = ("FAIL", str(exc)[:240])
    err = "" if deleted else _cleanup_doc(env, chain.kind, doc_id, True)[0]
    return _finish(res, err)


def _audit_steps(dl_id: int, memo: str) -> list[dict[str, Any]]:
    return [
        {"path": "vouchers/update", "body": {"type": "dispatch", "id": dl_id, "head": {"cMemo": memo}}},
        {"path": "vouchers/verify", "body": {"type": "dispatch", "id": dl_id, "action": "verify"}},
    ]


def _run_dispatch_audit(env: Env, spec: CaseSpec, negative: bool) -> tuple[str, str]:
    env.focus = env.bag["so_ship"]
    dl_id = _setup_doc(env, _GEN, dispatch_gen(env), "dispatch", verify=False)
    verified = False
    try:
        before_memo = _sql(env, spec, dispatch_memo_sql(dl_id))
        if negative:
            _prove_neg_with(env, _sql_exec(env, spec), "dispatch", _audit_steps(dl_id, _AUDIT_NEG_MEMO))
            got = _sql(env, spec, dispatch_memo_sql(dl_id))
            if got != before_memo:
                raise _ChainFail(f"回滚后备注应为 {before_memo!r}，实际 {got!r}")
            _assert_verified(env, spec, "dispatch", dl_id, "cleared")
            res = ("PASS", f"发货单 {dl_id} 改表头+审核回滚无变更")
        else:
            st, pl = _compose(env, _audit_steps(dl_id, _AUDIT_MEMO))
            _assert_ok(st, pl)
            verified = True
            got = _sql(env, spec, dispatch_memo_sql(dl_id))
            if got != _AUDIT_MEMO:
                raise _ChainFail(f"备注应为 {_AUDIT_MEMO!r}，实际 {got!r}")
            _assert_verified(env, spec, "dispatch", dl_id, "verified")
            _stash_cleanup(env, "dispatch", dl_id)
            return "PASS", f"发货单 {dl_id} 组合改表头并审核通过"
    except (_ChainFail, KeyError, RuntimeError, ValueError, U8CoError) as exc:
        res = ("FAIL", str(exc)[:240])
    return _finish(res, _cleanup_doc(env, "dispatch", dl_id, verified)[0])


_DISPATCH = {
    "order": lambda env, spec, neg: _run_create_verify(env, spec, _ORDER, neg),
    "dispatch": _run_dispatch_gen,
    "invoice": _run_invoice_gen,
    "invoice_undo": _run_invoice_undo,
    "order_void": lambda env, spec, neg: _run_void(env, spec, _ORDER_VOID, neg),
    "dispatch_void": lambda env, spec, neg: _run_void(env, spec, _DISP_VOID, neg),
    "dispatch_audit": _run_dispatch_audit,
    "sample_out": lambda env, spec, neg: _run_create_verify(env, spec, _SAMPLE, neg),
}


def compose_chain_op(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    args = dict(step.fields)
    mode = str(args.get("mode") or "")
    try:
        if mode == "cleanup":
            return _run_cleanup_with(env, spec, run_guarded)
        handler = _DISPATCH.get(str(args.get("chain") or ""))
        if handler is None:
            return "FAIL", "未知组合链路：" + str(args.get("chain") or "")
        return handler(env, spec, mode == "neg")
    except (_ChainFail, KeyError, RuntimeError, ValueError, U8CoError) as exc:
        return "FAIL", str(exc)[:240]


COMPOSE_CHAIN_OPS = {"compose_chain": compose_chain_op}
_TWO_STEP_CHAINS = frozenset(("order", "dispatch", "invoice", "dispatch_audit", "sample_out"))

_ORDER_TAGS = frozenset(("new:sale_order", "w:sale_order"))
_DISP_TAGS = frozenset(("new:dispatch", "new:sale_return", "w:dispatch"))
_INV_TAGS = frozenset(("new:sale_invoice", "w:sale_invoice"))
_OUT_TAGS = frozenset(("new:other_out", "w:other_out"))

_CHAIN_SPECS: tuple[tuple[str, str, str, tuple[str, ...], frozenset[str], tuple[str, ...]], ...] = (
    ("order", "compose-chain-order", "组合链路：销售订单新建+审核（$ref）", ("sale_master",), _ORDER_TAGS, (COMPOSE_ROUTE, _CREATE, _VERIFY, _DELETE)),
    ("dispatch", "compose-chain-dispatch", "组合链路：发货单参照订单生单+审核（$ref）", ("so_ship", "so_ship_line", "so_ship_wh"), _DISP_TAGS, (COMPOSE_ROUTE, _GEN, _VERIFY, _DELETE)),
    ("invoice", "compose-chain-invoice", "组合链路：销售发票参照发货单生单+复核（$ref）", ("inv_src", "inv_src_line"), _INV_TAGS, (COMPOSE_ROUTE, _GEN, _VERIFY, _DELETE)),
    ("invoice_undo", "compose-chain-invoice-undo", "组合链路：销售发票弃复+删除", ("inv_src", "inv_src_line"), _INV_TAGS, (COMPOSE_ROUTE, _GEN, _VERIFY, _DELETE)),
    ("order_void", "compose-chain-order-void", "组合链路：销售订单弃审+删除", ("sale_master",), _ORDER_TAGS, (COMPOSE_ROUTE, _CREATE, _VERIFY, _DELETE)),
    ("dispatch_void", "compose-chain-dispatch-void", "组合链路：发货单弃审+删除", ("so_ship", "so_ship_line", "so_ship_wh"), _DISP_TAGS, (COMPOSE_ROUTE, _GEN, _VERIFY, _DELETE)),
    ("dispatch_audit", "compose-chain-dispatch-audit", "组合链路：发货单改表头+审核", ("so_ship", "so_ship_line", "so_ship_wh"), _DISP_TAGS, (COMPOSE_ROUTE, _GEN, _UPDATE, _VERIFY, _DELETE)),
    ("sample_out", "compose-chain-sample-out", "组合链路：样品其他出库新建+审核（$ref）", ("other_out_master",), _OUT_TAGS, (COMPOSE_ROUTE, _CREATE, _VERIFY, _DELETE)),
)

COMPOSE_CHAIN_CLEANUP = {name: _compensate_chain for chain, name, *_rest in _CHAIN_SPECS if chain in _TWO_STEP_CHAINS}


def compose_chain_cases() -> list[CaseSpec]:
    cases: list[CaseSpec] = []
    for chain, name, title, needs, tags, routes in _CHAIN_SPECS:
        pos_step = Step("custom", sql_name="compose_chain", fields=(("chain", chain), ("mode", "pos")), id_from="none")
        pos_steps = (
            (pos_step, Step("custom", sql_name="compose_chain", fields=(("chain", chain), ("mode", "cleanup")), id_from="none"))
            if chain in _TWO_STEP_CHAINS
            else (pos_step,)
        )
        neg_step = Step("custom", sql_name="compose_chain", fields=(("chain", chain), ("mode", "neg")), id_from="none")
        cases.append(CaseSpec(name, title, needs, pos_steps, True, tags=tags, routes=routes, observe=(chain == "invoice")))
        cases.append(CaseSpec(name + "-neg", title + "（负例回滚）", needs, (neg_step,), True, tags=tags, routes=routes))
    return cases
