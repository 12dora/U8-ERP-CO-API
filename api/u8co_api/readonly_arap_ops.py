"""只读例外 type=arap 的可开放 (op, 单据类型)，与桥 ReadOnlyArapOps 同一份内容。

应收应付开放五个 op：手工核销 writeoff（路径 arap/writeoff）、制单 voucher（路径 arap/voucher）、应收侧取消核销
writeoff_cancel（路径 arap/writeoff/cancel）、应收凭证重做 voucher_redo（路径 arap/voucher/redo）与发票取消制单
voucher_delete（路径 arap/voucher/delete）；
自动核销 arap/writeoff/auto、取消处理 arap/process/cancel、
处理制单等其它 arap 路由不能开放（配置里写别的 op 让进程起不来）。
voucher 必须写，一项一对：writeoff 只能是收款单 ar_receipt 或付款单 ap_payment，按请求体 receipt.type 比较；
writeoff_cancel 只能是 ar_receipt，请求体没有 receipt，按请求体 flag 比较（必填，只认 AR；AP 付款核销的取消、缺 flag 都不放行）；
voucher_redo 只能是 sale_invoice，请求体 flag 必须是 AR、顶层 type 必须等于它；
voucher_delete 可以是 sale_invoice 或 purchase_invoice，请求体 flag 须与 voucher 同侧（AR / AP）、顶层 type 必须等于它；
带 with_arap_unverify: true 时另由 write_implied 要求匹配的 vouchers/arap_unverify 例外（with_arap_unverify 不是布尔时不放行）；
voucher 只能是 VOUCHER_KINDS 之一，按请求体顶层 type 比较，合并制单的 ids 里每一项的 type 也必须是它。
放行还要求路径恰为 arap_route(op)（writeoff_cancel 是 arap/writeoff/cancel，voucher_redo 是 arap/voucher/redo，
voucher_delete 是 arap/voucher/delete，其余 arap/<op>）、写入分类是 (arap, op)，
比较区分大小写。callers 行与 operators 行都可以用。
制单带 with_arap_verify: true（只用于发票预演：同一回滚事务里先应收 / 应付审核再拼凭证）时，除了命中 arap/voucher 例外，
必须是预演（dry_run: true），且它先做的审核（pre_audit_ask：同账套、同操作员、同信任项、该单据类型的
vouchers/verify action=arap_verify）单独发也会被某条 vouchers/arap_verify 例外放行（两条的 operators 行、callers 行
可以不同），由 readonly_exceptions.match_of 判定（同桥 ReadOnlyGate.Matches）。with_arap_verify 不是布尔时不放行。
"""

from __future__ import annotations

from u8co_api.co_models_arap import INVOICE_TYPES
from u8co_api.co_models_arap_voucher import ARAP_FLAG
from u8co_api.readonly_voucher_ops import voucher_route
from u8co_api.write_class import classify
from u8co_api.write_implied import WITH_ARAP_UNVERIFY

ARAP_OPS = ("writeoff", "voucher", "writeoff_cancel", "voucher_redo", "voucher_delete")
ARAP_VOUCHERS = ("ar_receipt", "ap_payment")
VOUCHER_KINDS = ("sale_invoice", "ar_receipt", "purchase_invoice", "ap_payment")
CANCEL_VOUCHERS = ("ar_receipt",)
REDO_VOUCHERS = ("sale_invoice",)
DELETE_VOUCHERS = tuple(kind for kind in VOUCHER_KINDS if kind in INVOICE_TYPES)
_KINDS = {
    "writeoff": ARAP_VOUCHERS,
    "voucher": VOUCHER_KINDS,
    "writeoff_cancel": CANCEL_VOUCHERS,
    "voucher_redo": REDO_VOUCHERS,
    "voucher_delete": DELETE_VOUCHERS,
}
_PREFIX = "co:arap/"
# op 与路径不同名的：取消核销、凭证重做、取消制单。
_PATHS = {
    "writeoff_cancel": "writeoff/cancel",
    "voucher_redo": "voucher/redo",
    "voucher_delete": "voucher/delete",
}
_CANCEL = "writeoff_cancel"
_REDO = "voucher_redo"
_DELETE = "voucher_delete"
# 取消核销请求体的应收侧标志（flag 是 AR / AP，必填）。
_AR_FLAG = "AR"
_CLASS_TYPE = "arap"
_RECEIPT = "receipt"
# 制单预演先模拟审核（同桥 ArapVoucherPreAudit.Field）；它对应的单独请求是 vouchers/verify action=arap_verify。
PRE_AUDIT = "with_arap_verify"
_ARAP_VERIFY = "arap_verify"


def arap_kinds(op: str) -> tuple[str, ...]:
    """该 op 可开放的单据类型；不是可开放的 op 时为空。"""
    return _KINDS.get(op, ())


def arap_route(op: str) -> str:
    """该 op 放行的审计动作 co:arap/<路径>；writeoff_cancel 是 co:arap/writeoff/cancel，voucher_redo 是 co:arap/voucher/redo。"""
    return _PREFIX + _PATHS.get(op, op)


def arap_voucher(where: str, op: str, item: dict) -> str:
    """配置项 voucher：必须给出，且是该 op 可开放的单据类型。无效时让进程起不来。"""
    if "voucher" not in item:
        raise SystemExit(f"{where}.voucher 在 type=arap 时必须给出")
    voucher = item["voucher"]
    kinds = arap_kinds(op)
    if not isinstance(voucher, str) or voucher not in kinds:
        raise SystemExit(f"{where}.voucher 在 type=arap 的 op={op} 时只能是 {'、'.join(kinds)}")
    return voucher


def arap_covers(op: str, voucher: str | None, action: str, payload: dict) -> bool:
    """路径恰为 arap_route(op)、op 与单据类型都可开放、写入分类是 (arap, op)、
    请求体的单据类型等于规则的单据类型才放行（核销看 receipt.type，制单看 type 与 ids[].type，取消核销看 flag 是 AR，
    凭证重做看 flag 是 AR 且 type 等于规则的单据类型）。"""
    if voucher not in arap_kinds(op) or action != arap_route(op):
        return False
    info = classify(action, payload)
    if info is None or info.type != _CLASS_TYPE or info.op != op:
        return False
    return _body_ok(op, voucher, payload)


def _body_ok(op: str, voucher: str, payload: dict) -> bool:
    if op == "voucher":
        return _voucher_kind_ok(payload, voucher)
    if op == _CANCEL:
        return payload.get("flag") == _AR_FLAG
    if op == _REDO:
        return payload.get("flag") == _AR_FLAG and payload.get("type") == voucher
    if op == _DELETE:
        return _delete_body_ok(payload, voucher)
    receipt = payload.get(_RECEIPT)
    return isinstance(receipt, dict) and receipt.get("type") == voucher


def _delete_body_ok(payload: dict, voucher: str) -> bool:
    # with_arap_unverify 给了却不是布尔：不放行（同桥 ReadOnlyArapOps.DeleteBodyOk）；
    # 为 true 时连带要求的 vouchers/arap_unverify 例外由 write_implied.implied 判定。
    unverify = payload.get(WITH_ARAP_UNVERIFY)
    if unverify is not None and not isinstance(unverify, bool):
        return False
    side = ARAP_FLAG.get(voucher)
    return side is not None and payload.get("flag") == side and payload.get("type") == voucher


def pre_audit_ask(action: str, payload: dict) -> tuple[str, dict] | None:
    """arap/voucher 带 with_arap_verify: true 时，它先做的审核写成单独请求：(vouchers/verify 的动作, 请求体)，
    请求体只有同一个 acc、operator、顶层 type（合并制单的 ids 由 arap_covers 保证都是它）和 action=arap_verify。
    别的请求为 None。只读例外要制单是预演（dry_run: true）、且这个请求也命中 vouchers/arap_verify 例外才放行制单
    （同桥 ReadOnlyGate.PreAuditAsk）。"""
    if action != _PREFIX + "voucher" or payload.get(PRE_AUDIT) is not True:
        return None
    ask = {key: payload.get(key) for key in ("acc", "operator", "type")}
    ask["action"] = _ARAP_VERIFY
    return voucher_route(_ARAP_VERIFY), ask


def _voucher_kind_ok(payload: dict, voucher: str) -> bool:
    # with_arap_verify 给了却不是布尔：不放行（同桥 VoucherKindOk）。为 true 时的 dry_run 与 vouchers/arap_verify 例外
    # 由 readonly_exceptions.match_of 判定（pre_audit_ask），与桥 ReadOnlyGate.Matches 同一处。
    flag = payload.get(PRE_AUDIT)
    if flag is not None and not isinstance(flag, bool):
        return False
    if payload.get("type") != voucher:
        return False
    ids = payload.get("ids")
    if ids is None:
        return True
    if not isinstance(ids, list):
        return False
    return all(isinstance(one, dict) and one.get("type") == voucher for one in ids)
