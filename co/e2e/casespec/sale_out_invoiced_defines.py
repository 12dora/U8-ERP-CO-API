"""销售出库单已有下游销售发票时修改表头自定义项的端到端用例（全部自建自删）。

- sale-out-invoiced-defines：自建销售订单 → 发货单 → 未审核销售出库单 → 关联销售发票（isaleoutid / fSettleQty）；
  验证仅改表头自定义项（cdefine1 与账套实有的 chdefineN）成功且不改动 fSettleQty / 发票关联，混合备注 / 改行数量 /
  reverify / 删除仍 409 state_mismatch「单据已有下游单据」；删发票并审核出库单后，已审核出库单改表头自定义项仍 409「单据已审核」。
- dry-sale-out-invoiced-defines：同一前置状态下带 dry_run: true 预演仅改表头自定义项，验证 200 rollback、
  docs 预览带新值且库里原值与发票关联不变。
"""

from __future__ import annotations

from dataclasses import dataclass
from decimal import Decimal

from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.dispatch_hdefine_update import _check_map, _Col, _same
from co.e2e.casespec.dispatch_hdefine_update_sql import head_col
from co.e2e.casespec.dispatch_line_bdefine_sql import kind_of
from co.e2e.casespec.sale_edit_more_body import expect_err, expect_ok, gen_doc, verify_doc
from co.e2e.casespec.sale_out_invoiced_defines_sql import out_extra_cols_sql, out_invoice_link_sql, out_state_sql
from co.e2e.casespec.stock_plus import _dec, _dispatch, _Fail, _NotApplicable, _Run, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import safe_lot

_UPDATE = "/v1/vouchers/update"
_LOAD = "/v1/vouchers/load"
_DELETE = "/v1/vouchers/delete"
_QTY = 2
_INV_QTY = 1
_INTS = frozenset(("int", "smallint", "tinyint", "bigint"))
_FIXED = frozenset(("decimal", "numeric"))
_DOWNSTREAM_MSG = "单据已有下游单据"


@dataclass(frozen=True)
class _Chain:
    out_id: int
    out_line_id: int
    inv_id: int
    cols: list[_Col]


def _pick_val(type_name: str, size: tuple[int, int], today: str, alt: bool) -> str:
    kind = kind_of(type_name)
    if kind == "number":
        raw = "24" if alt else "12"
        low = type_name.strip().lower()
        whole = low in _INTS or (low in _FIXED and size[1] == 0)
        return raw if whole else (raw + ".5")
    if kind == "date":
        return today
    raw = "DEMO-H2" if alt else "DEMO-H1"
    return raw[: size[0]] if size[0] > 0 else raw


def _parse_col(row: str, today: str, alt: bool) -> _Col | None:
    parts = row.strip().split("|")
    if len(parts) != 4:
        return None
    name, kind = head_col(parts[0]), kind_of(parts[1])
    if not name or not kind:
        return None
    width = int(parts[2]) if parts[2].lstrip("-").isdigit() else 0
    scale = int(parts[3]) if parts[3].isdigit() else 0
    if kind == "text" and width == 0:
        return None
    return _Col(name, kind, _pick_val(parts[1], (width, scale), today, alt))


def _extra_cols(run: _Run, alt: bool = False) -> list[_Col]:
    """最多取 2 个靠前的可用表头扩展列；没有时返回空列表（仍可测 cdefine1）。"""
    cols: list[_Col] = []
    for row in run.cells(out_extra_cols_sql()):
        col = _parse_col(row, run.env.today, alt)
        if col is not None:
            cols.append(col)
            if len(cols) >= 2:
                break
    return cols


def _build_chain(run: _Run) -> _Chain:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套挑不到非货位仓里可用量 >= 4 的可销售简单存货")
    so = _sale_order(run, parts, _QTY)
    dl, dl_line = _dispatch(run, so, safe_lot(parts[5]), _QTY, "")
    out_id = _sale_out(run, dl, dl_line, [(_QTY, "", "")])
    inv_id = gen_doc(
        run,
        "sale_invoice",
        dl,
        [{"source_line_id": int(dl_line), "quantity": _INV_QTY}],
        {"head": {"cVouchType": "26", "dDate": run.env.today}},
    )
    link = _read_link(run, out_id, inv_id)
    if link[1] != Decimal(_QTY) or link[2] != Decimal(_INV_QTY) or link[3] != link[0]:
        raise _Fail(f"出库单 {out_id} 未与发票 {inv_id} 关联：{link}")
    return _Chain(out_id, link[0], inv_id, _extra_cols(run))


def _read_link(run: _Run, out_id: int, inv_id: int) -> tuple[int, Decimal, Decimal, int]:
    raw = run.cell(out_invoice_link_sql(str(out_id), str(inv_id)))
    parts = raw.split("|")
    if len(parts) != 4 or not parts[0].isdigit() or not parts[3].isdigit():
        raise _Fail(f"出库单 {out_id} 下游发票关联读回异常：{raw or '无'}")
    return int(parts[0]), _dec(parts[1]), _dec(parts[2]), int(parts[3])


def _check_state(run: _Run, chain: _Chain, want_cdef1: str, cols: list[_Col]) -> str:
    raw = run.cell(out_state_sql(str(chain.out_id), [(c.name, c.kind) for c in cols]))
    parts = raw.split("|")
    if len(parts) != 2 + len(cols):
        raise _Fail(f"出库单 {chain.out_id} 表头状态读回异常：{raw or '无'}")
    if parts[1] != want_cdef1:
        raise _Fail(f"库里 cDefine1 应为 {want_cdef1 or '空'}，实际 {parts[1] or '空'}")
    for col, got in zip(cols, parts[2:]):
        if not _same(col.kind, col.value, got):
            raise _Fail(f"库里 {col.name} 应为 {col.value or '空'}，实际 {got or '空'}")
    return parts[0]


def _check_link_intact(run: _Run, chain: _Chain, expect_settled: int) -> None:
    link = _read_link(run, chain.out_id, chain.inv_id)
    want_link = chain.out_line_id if expect_settled > 0 else 0
    if link[1] != Decimal(_QTY) or link[2] != Decimal(expect_settled) or link[3] != want_link:
        raise _Fail(f"出库单 {chain.out_id} 数量/已开票/关联变动：期望 {_QTY}/{expect_settled}/{want_link}，实际 {link}")


def _refuse_downstream(run: _Run, chain: _Chain) -> None:
    out_id = chain.out_id
    cases = (
        (_UPDATE, {"type": "sale_out", "id": out_id, "head": {"cdefine1": "BLOCK", "cmemo": "BLOCK"}}, "混合备注"),
        (_UPDATE, {"type": "sale_out", "id": out_id, "lines": [{"op": "update", "line_id": chain.out_line_id, "iquantity": 1}]}, "改行数量"),
        (_UPDATE, {"type": "sale_out", "id": out_id, "head": {"cdefine1": "BLOCK"}, "reverify": True}, "带 reverify"),
        (_DELETE, {"type": "sale_out", "id": out_id}, "删除出库单"),
    )
    for route, body, label in cases:
        st, payload = run.send(route, body)
        expect_err(st, payload, 409, "state_mismatch", label)
        if _DOWNSTREAM_MSG not in str(payload.get("message") or ""):
            raise _Fail(f"{label}应提示「{_DOWNSTREAM_MSG}」，实际 {payload}")


def _check_audited_refusal(run: _Run, chain: _Chain, final_cols: list[_Col]) -> None:
    run.settle(1)
    _check_link_intact(run, chain, 0)
    verify_doc(run, "sale_out", chain.out_id)
    st_aud, p_aud = run.send(_UPDATE, {"type": "sale_out", "id": chain.out_id, "head": {"cdefine1": "AUD-NO"}})
    expect_err(st_aud, p_aud, 409, "state_mismatch", "已审核出库单改表头自定义项")
    if "已审核" not in str(p_aud.get("message") or ""):
        raise _Fail(f"已审核拒绝文案应含「已审核」，实际 {p_aud}")
    if not _check_state(run, chain, "DEMO-D1", final_cols):
        raise _Fail("已审核拒绝后审核人不应为空")


def sale_out_invoiced_defines_body(run: _Run) -> tuple[str, str]:
    chain = _build_chain(run)
    head = {"cdefine1": "DEMO-D1", **{c.name: c.value for c in chain.cols}}
    st, payload = run.send(_UPDATE, {"type": "sale_out", "id": chain.out_id, "head": head})
    expect_ok(st, payload, "已开票未审核出库单仅改表头自定义项")
    if _check_state(run, chain, "DEMO-D1", chain.cols):
        raise _Fail("未审核出库单改自定义项后不应变为已审核")
    loaded = run.ok(_LOAD, {"type": "sale_out", "id": chain.out_id}, "读取已开票出库单")
    loaded_head = loaded.get("head") or {}
    if str(loaded_head.get("cdefine1") or "").strip() != "DEMO-D1":
        raise _Fail(f"vouchers/load 表头 cdefine1 不符：{loaded_head.get('cdefine1')}")
    _check_map("vouchers/load 表头扩展自定义项", loaded_head, chain.cols)
    _check_link_intact(run, chain, _INV_QTY)
    final_cols = chain.cols
    if chain.cols:
        alt_cols = _extra_cols(run, alt=True)
        st2, p2 = run.send(_UPDATE, {"type": "sale_out", "id": chain.out_id, "head": {c.name: c.value for c in alt_cols}})
        expect_ok(st2, p2, "已开票未审核出库单仅改 chdefineN")
        _check_state(run, chain, "DEMO-D1", alt_cols)
        _check_link_intact(run, chain, _INV_QTY)
        final_cols = alt_cols
    _refuse_downstream(run, chain)
    _check_state(run, chain, "DEMO-D1", final_cols)
    _check_audited_refusal(run, chain, final_cols)
    used = ",".join(["cdefine1"] + [c.name for c in final_cols])
    return "PASS", f"出库单 {chain.out_id}（下游发票 {chain.inv_id}）仅改 {used} 成功且 fSettleQty 不变；非自定义项/改量/reverify/删除与已审核均 409"


def dry_sale_out_invoiced_defines_body(run: _Run) -> tuple[str, str]:
    chain = _build_chain(run)
    blank_cols = [_Col(c.name, c.kind, "") for c in chain.cols]
    _check_state(run, chain, "", blank_cols)
    head = {"cdefine1": "DRY-D1", **{c.name: c.value for c in chain.cols}}
    payload = run.ok(_UPDATE, {"type": "sale_out", "id": chain.out_id, "head": head, "dry_run": True}, "预演已开票出库单改表头自定义项")
    if payload.get("dry_run") is not True or payload.get("mode") != "rollback":
        raise _Fail(f"预演响应应为 dry_run=true / mode=rollback，实际 {payload}")
    _check_state(run, chain, "", blank_cols)
    _check_link_intact(run, chain, _INV_QTY)
    for doc in payload.get("docs") or []:
        if isinstance(doc, dict) and doc.get("type") == "sale_out" and isinstance(doc.get("head"), dict):
            if str(doc["head"].get("cdefine1") or "").strip() != "DRY-D1":
                raise _Fail(f"预演 docs cdefine1 应为 DRY-D1，实际 {doc['head'].get('cdefine1')}")
            _check_map("预演 docs 表头扩展自定义项", doc["head"], chain.cols)
            return "PASS", f"预演已开票出库单 {chain.out_id}（下游发票 {chain.inv_id}）改表头自定义项回滚且 docs 带新值"
    raise _Fail("预演 docs 里没有销售出库单表头")
