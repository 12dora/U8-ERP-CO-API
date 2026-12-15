"""发票取消制单连带弃审（`ar-invoice-unaudit`、`ap-invoice-unaudit`）。

ar-invoice-unaudit（销售发票，必跑用例 optional=False；缺挑单数据时由 runner 按 needs 记 SKIP，sparse_samples 记 N/A，
进入步骤后缺数据即 FAIL；先做 arap_ctl 应收受控科目检查）：
  生成销售发票 → 复核 → 应收审核 → 制单 → 有凭证直接应收弃审 409 →
  自建 0.01 收款单并制单，带 type=sale_invoice 取消收款单凭证 409（来源闸），普通取消收款单凭证 →
  收款单与本发票核销 0.01 → 带 type=sale_invoice + with_arap_unverify=true 取消发票凭证 409（核销拦弃审），
  SQL 核对凭证与应收审核都在（整笔回滚）→ 取消核销、弃审并删收款单 →
  预演取消制单连带弃审（dry_run=true）：detail.sources 含本发票且 arap_verified=false，SQL 核对凭证与审核都在 →
  正式一次调用取消制单连带弃审：deleted=true、sources 含 arap_verified=false，SQL 核对凭证与应收审核全清 →
  弃复 → 删除（200 或残留 409）。
ap-invoice-unaudit（采购发票，有数据则跑合并路径，无数据明确记 N/A 原因）：
  挑已复核未应付审核的本币采购发票 → 应付审核 → 制单 → 有凭证直接弃审 409 →
  预演取消制单连带弃审（验证 sources 与回滚）→ 正式一次调用取消制单连带弃审（验证凭证与应付审核全清）。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.arap_ctl import ctl_step_for
from co.e2e.casespec.arap_gen_bodies import _parts
from co.e2e.casespec.arap_voucher_unaudit_sql import (
    ap_left_sql,
    ap_state_sql,
    ar_left_sql,
    ar_state_sql,
    pick_pu_invoice_sql,
    sale_head_sql,
)
from co.e2e.casespec.env import Env
from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _NotApplicable, _Run, _dec, _guard

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_VOUCHER = "/v1/arap/voucher"
_DROP = "/v1/arap/voucher/delete"
_WO = "/v1/arap/writeoff"
_WO_CANCEL = "/v1/arap/writeoff/cancel"


def _expect_409(run: _Run, route: str, body: dict, what: str) -> None:
    status, payload = run.send(route, body)
    if status != 409 or payload.get("code") != "state_mismatch":
        raise _Fail(f"{what} 应 409 state_mismatch，实际 {status} {payload.get('code')} {payload.get('message')}"[:220])


def _state_parts(run: _Run, query: str, what: str) -> tuple[int, int, int, int]:
    parts = run.pick(query, 4)
    if parts is None:
        raise _Fail(f"{what} 回读失败")
    return tuple(int(p) for p in parts)  # type: ignore[return-value]


def _check_present(run: _Run, query: str, what: str) -> None:
    gl_n, det_n, aud, own_n = _state_parts(run, query, what)
    if gl_n < 2 or det_n < 1 or aud != 1 or own_n < 1:
        raise _Fail(f"{what} 后凭证或审核丢失（gl={gl_n}, pz={det_n}, aud={aud}, own={own_n}）")


def _check_cleared(run: _Run, state_q: str, left_q: str, what: str) -> None:
    if run.cell(left_q) != "0":
        raise _Fail(f"{what} 后仍有凭证或回写残留")
    gl_n, det_n, aud, own_n = _state_parts(run, state_q, what)
    if gl_n != 0 or det_n != 0 or aud != 0 or own_n != 0:
        raise _Fail(f"{what} 后未清干净（gl={gl_n}, pz={det_n}, aud={aud}, own={own_n}）")


def _check_sources(sources: object, kind: str, doc_id: int, code: str, what: str) -> None:
    want = [{"type": kind, "id": doc_id, "code": code, "arap_verified": False}]
    if sources != want:
        raise _Fail(f"{what} sources 应为 {want}，实际 {sources}")


def _make_sale_invoice(run: _Run) -> tuple[int, str, str]:
    dl_raw = run.env.bag.get("arv_inv", "")
    line_raw = run.env.bag.get("arv_inv_line", "")
    if not dl_raw or not line_raw:
        raise _Fail("缺少销售发货单挑单数据（arv_inv / arv_inv_line）")
    gen_body = {"type": "sale_invoice", "id": int(safe_id(dl_raw)), "lines": [{"source_line_id": int(safe_id(line_raw)), "quantity": 1}]}
    inv = run.made(_GEN, gen_body, "发货单生成销售发票")
    run.drop("sale_invoice", inv)
    parts = run.pick(sale_head_sql(str(inv)), 3)
    if parts is None or not parts[0] or not parts[1]:
        raise _Fail(f"读销售发票 {inv} 表头失败")
    if _dec(parts[2]) < Decimal("0.01"):
        raise _Fail(f"销售发票 {inv} 价税合计小于 0.01，无法做核销回滚负向校验")
    return inv, parts[0], parts[1]


def _make_receipt(run: _Run, cus: str) -> int:
    raw = run.env.bag.get("ar_master", "")
    if not raw:
        raise _Fail("缺少应收主数据挑单（ar_master）")
    _cus, dep, person, ctrl, bank, settle, _bill = _parts(raw, 7)
    head = {
        "cDwCode": cus,
        "cDeptCode": dep,
        "cPerson": person,
        "cSSCode": settle,
        "cCode": bank,
        "dVouchDate": run.env.today,
        "cDigest": "CO桥连带弃审负向",
    }
    rcpt = run.made(_CREATE, {"type": "ar_receipt", "head": head, "lines": [{"iType": 0, "cKm": ctrl, "iAmt": 0.01}]}, "建临时收款单")
    run.drop("ar_receipt", rcpt)
    run.ok(_VERIFY, {"type": "ar_receipt", "id": rcpt, "action": "verify"}, "审核临时收款单")
    run.unverify("ar_receipt", rcpt)
    return rcpt


def _check_negatives(run: _Run, inv: int, cus: str, inv_pz: str) -> None:
    """负向校验：(1) 非发票凭证按 type=sale_invoice 取消制单 409；(2) 有核销时连带弃审 409 且整笔回滚（凭证仍在）。"""
    rcpt = _make_receipt(run, cus)
    rcpt_pz = str(run.ok(_VOUCHER, {"flag": "AR", "type": "ar_receipt", "id": rcpt}, "收款单制单").get("pz_id") or "")
    if not rcpt_pz.startswith("AR"):
        raise _Fail(f"收款单制单未返回 AR 外部业务号：{rcpt_pz}")
    run.undo.append((_DROP, {"flag": "AR", "pz_id": rcpt_pz}, "取消收款单凭证"))
    _expect_409(run, _DROP, {"flag": "AR", "pz_id": rcpt_pz, "type": "sale_invoice"}, "收款单凭证按销售发票取消制单")
    run.settle(1)
    wo = run.ok(
        _WO,
        {"receipt": {"type": "ar_receipt", "id": rcpt}, "items": [{"type": "sale_invoice", "id": inv, "amount": 0.01}]},
        "发票与收款单核销 0.01",
    )
    cancel_no = str(wo.get("cancel_no") or "")
    if not cancel_no.startswith("HXAR"):
        raise _Fail(f"核销未返回 HXAR 核销号：{cancel_no}")
    run.undo.append((_WO_CANCEL, {"flag": "AR", "cancel_no": cancel_no}, "取消核销"))
    _expect_409(
        run,
        _DROP,
        {"flag": "AR", "pz_id": inv_pz, "type": "sale_invoice", "with_arap_unverify": True},
        "有核销时取消制单连带弃审",
    )
    _check_present(run, ar_state_sql(str(inv), inv_pz), "有核销拒绝后回滚")
    # 取消核销、弃审并删临时收款单。
    run.settle(3)


def _ar_combined_delete(run: _Run, inv: int, code: str, pz: str) -> None:
    body = {"flag": "AR", "pz_id": pz, "type": "sale_invoice", "with_arap_unverify": True}
    dry = run.ok(_DROP, {**body, "dry_run": True}, "预演取消制单连带弃审")
    if dry.get("dry_run") is not True or dry.get("mode") != "rollback":
        raise _Fail(f"预演响应应为 rollback 模式：{dry.get('dry_run')}/{dry.get('mode')}")
    detail = dry.get("detail") or {}
    _check_sources(detail.get("sources"), "sale_invoice", inv, code, "预演 detail")
    _check_sources((detail.get("gl") or {}).get("sources"), "sale_invoice", inv, code, "预演 detail.gl")
    _check_present(run, ar_state_sql(str(inv), pz), "预演回滚")
    real = run.ok(_DROP, body, "正式取消制单连带弃审")
    if real.get("deleted") is not True or real.get("pz_id") != pz:
        raise _Fail(f"正式响应缺少 deleted/pz_id：{real}")
    _check_sources(real.get("sources"), "sale_invoice", inv, code, "正式响应")
    # 凭证与应收审核已在同一调用内清干净，弹出对应的清理项。
    run.undo.pop()
    run.undo.pop()
    _check_cleared(run, ar_state_sql(str(inv), pz), ar_left_sql(str(inv), pz), "正式取消制单连带弃审")


def _ar_body(run: _Run) -> tuple[str, str]:
    inv, code, cus = _make_sale_invoice(run)
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "verify"}, "复核销售发票")
    run.unverify("sale_invoice", inv)
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_verify"}, "销售发票应收审核")
    run.undo.append((_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_unverify"}, "销售发票应收弃审"))
    pz = str(run.ok(_VOUCHER, {"flag": "AR", "type": "sale_invoice", "id": inv}, "销售发票制单").get("pz_id") or "")
    if not pz.startswith("AR"):
        raise _Fail(f"制单未返回 AR 外部业务号：{pz}")
    run.undo.append((_DROP, {"flag": "AR", "pz_id": pz}, "取消销售发票凭证"))
    _expect_409(run, _VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_unverify"}, "有凭证直接应收弃审")
    _check_negatives(run, inv, cus, pz)
    _ar_combined_delete(run, inv, code, pz)
    # 弃复，再删除发票（删除 409 留给快照还原，同 ar-voucher）。
    run.settle(1)
    route, extra, what = run.undo.pop()
    status, payload = run.send(route, extra)
    if status == 200:
        return "PASS", f"销售发票 {inv}（{code}）凭证 {pz}：来源闸/核销回滚 409、预演与一步取消制单+弃审全清，已清理"
    if status == 409 and payload.get("code") == "state_mismatch":
        return "PASS", f"销售发票 {inv}（{code}）凭证 {pz}：一步取消制单+弃审与回滚通过（删发票 409 留快照）"
    raise _Fail(f"{what} {inv}：{status} {payload.get('code')} {payload.get('message')}"[:220])


def _ap_body(run: _Run) -> tuple[str, str]:
    picked = run.pick(pick_pu_invoice_sql(), 2)
    if picked is None or not picked[0] or not picked[1]:
        raise _NotApplicable("账套没有已复核、未应付审核的本币采购发票")
    pbv = int(safe_id(picked[0]))
    code = picked[1]
    run.ok(_VERIFY, {"type": "purchase_invoice", "id": pbv, "action": "arap_verify"}, "采购发票应付审核")
    run.undo.append((_VERIFY, {"type": "purchase_invoice", "id": pbv, "action": "arap_unverify"}, "采购发票应付弃审"))
    pz = str(run.ok(_VOUCHER, {"flag": "AP", "type": "purchase_invoice", "id": pbv, "voucher_date": run.env.today}, "采购发票制单").get("pz_id") or "")
    if not pz.startswith("AP"):
        raise _Fail(f"采购发票制单未返回 AP 外部业务号：{pz}")
    run.undo.append((_DROP, {"flag": "AP", "pz_id": pz}, "取消采购发票凭证"))
    _expect_409(run, _VERIFY, {"type": "purchase_invoice", "id": pbv, "action": "arap_unverify"}, "有凭证直接应付弃审")
    body = {"flag": "AP", "pz_id": pz, "type": "purchase_invoice", "with_arap_unverify": True}
    dry = run.ok(_DROP, {**body, "dry_run": True}, "预演采购取消制单连带弃审")
    if dry.get("dry_run") is not True or dry.get("mode") != "rollback":
        raise _Fail(f"预演响应应为 rollback 模式：{dry.get('dry_run')}/{dry.get('mode')}")
    _check_sources((dry.get("detail") or {}).get("sources"), "purchase_invoice", pbv, code, "采购预演 detail")
    _check_present(run, ap_state_sql(str(pbv), pz), "采购预演回滚")
    real = run.ok(_DROP, body, "正式采购取消制单连带弃审")
    if real.get("deleted") is not True or real.get("pz_id") != pz:
        raise _Fail(f"正式采购响应缺少 deleted/pz_id：{real}")
    _check_sources(real.get("sources"), "purchase_invoice", pbv, code, "正式采购响应")
    run.undo.pop()
    run.undo.pop()
    _check_cleared(run, ap_state_sql(str(pbv), pz), ap_left_sql(str(pbv), pz), "正式采购取消制单连带弃审")
    return "PASS", f"采购发票 {pbv}（{code}）凭证 {pz}：预演与一步取消制单+应付弃审全清"


def ar_invoice_unaudit(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _ar_body)


def ap_invoice_unaudit(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _ap_body)


VOUCHER_UNAUDIT_OPS = {
    "ar_invoice_unaudit": ar_invoice_unaudit,
    "ap_invoice_unaudit": ap_invoice_unaudit,
}

_AR_ROUTES = (_GEN, _CREATE, _VERIFY, _DELETE, _VOUCHER, _DROP, _WO, _WO_CANCEL)
_AP_ROUTES = (_VERIFY, _VOUCHER, _DROP)


def voucher_unaudit_cases() -> list[CaseSpec]:
    ar_steps = (ctl_step_for("ar_master"), Step("custom", sql_name="ar_invoice_unaudit", id_from="none"))
    ar_title = (
        "销售发票一步取消制单连带应收弃审：有凭证弃审 409、非发票凭证按 sale_invoice 取消 409、有核销时连带弃审 409 且回滚"
        "（凭证与审核仍在）、预演返回 sources 且回滚、正式一步删凭证并弃审、弃复删除"
    )
    ar_tags = frozenset(("src:dispatch:arv_inv", "w:sale_invoice", "w:ar_receipt", "gl", "new:gl:转"))
    ar_case = CaseSpec(
        "ar-invoice-unaudit", ar_title, ("arv_inv", "arv_inv_line", "ar_master"), ar_steps, True, tags=ar_tags, routes=_AR_ROUTES
    )
    ap_step = Step("custom", sql_name="ap_invoice_unaudit", id_from="none")
    ap_title = "采购发票一步取消制单连带应付弃审：预演返回 sources 且回滚、正式一步删凭证并应付弃审（无采购发票数据记 N/A）"
    ap_tags = frozenset(("w:purchase_invoice", "gl", "new:gl:转"))
    ap_case = CaseSpec("ap-invoice-unaudit", ap_title, (), (ap_step,), True, optional=True, tags=ap_tags, routes=_AP_ROUTES)
    return [ar_case, ap_case]
