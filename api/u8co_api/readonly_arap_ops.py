"""只读例外 type=arap 的可开放 (op, 单据类型)，与桥 ReadOnlyArapOps 同一份内容。

应收应付开放两个 op：手工核销 writeoff（路径 arap/writeoff）与制单 voucher（路径 arap/voucher）；自动核销 arap/writeoff/auto、
取消核销 arap/writeoff/cancel、取消制单 arap/voucher/delete、处理制单等其它 arap 路由不能开放（配置里写别的 op 让进程起不来）。
voucher 必须写，一项一对：writeoff 只能是收款单 ar_receipt 或付款单 ap_payment，按请求体 receipt.type 比较；
voucher 只能是 VOUCHER_KINDS 之一，按请求体顶层 type 比较，合并制单的 ids 里每一项的 type 也必须是它。
放行还要求路径恰为 arap/<op>、写入分类是 (arap, op)，比较区分大小写。callers 行与 operators 行都可以用。
"""

from __future__ import annotations

from u8co_api.write_class import classify

ARAP_OPS = ("writeoff", "voucher")
ARAP_VOUCHERS = ("ar_receipt", "ap_payment")
VOUCHER_KINDS = ("sale_invoice", "ar_receipt", "purchase_invoice", "ap_payment")
_KINDS = {"writeoff": ARAP_VOUCHERS, "voucher": VOUCHER_KINDS}
_PREFIX = "co:arap/"
_CLASS_TYPE = "arap"
_RECEIPT = "receipt"


def arap_kinds(op: str) -> tuple[str, ...]:
    """该 op 可开放的单据类型；不是可开放的 op 时为空。"""
    return _KINDS.get(op, ())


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
    """路径恰为 arap/<op>、op 与单据类型都可开放、写入分类是 (arap, op)、
    请求体的单据类型等于规则的单据类型才放行（核销看 receipt.type，制单看 type 与 ids[].type）。"""
    if voucher not in arap_kinds(op) or action != _PREFIX + op:
        return False
    info = classify(action, payload)
    if info is None or info.type != _CLASS_TYPE or info.op != op:
        return False
    if op == "voucher":
        return _voucher_kind_ok(payload, voucher)
    receipt = payload.get(_RECEIPT)
    return isinstance(receipt, dict) and receipt.get("type") == voucher


def _voucher_kind_ok(payload: dict, voucher: str) -> bool:
    if payload.get("type") != voucher:
        return False
    ids = payload.get("ids")
    if ids is None:
        return True
    if not isinstance(ids, list):
        return False
    return all(isinstance(one, dict) and one.get("type") == voucher for one in ids)
