"""已审核单据变更 voucher_change（vouchers/change）：发货单、销售订单、采购订单、到货单，单据保持已审核。混入 U8CoClient。

head、lines 同修改（update_voucher）；reason 只有发货单可填（1 到 120 字，写入变更原因）。数量下限、关闭、锁定、审批流等
检查在桥。未审核的单据用 update_voucher。
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common
from co.client.u8co_idem import with_key
from co.client.u8co_rows import _present_lines, _present_row

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

CHANGE_KINDS = ("dispatch", "sale_order", "purchase_order", "arrival")
REASON_MAX = 120


@dataclass(frozen=True)
class VoucherChange:
    """变更一张已审核单据（call.doc_id）。head 和 lines 至少有一项非空。"""

    kind: str
    head: Any
    lines: Any
    reason: str | None = None


class U8CoChangeMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def voucher_change(self, call: U8Call, change: VoucherChange, idempotency_key: str | None = None) -> dict[str, Any]:
        if type(call.doc_id) is not int or call.doc_id <= 0:
            raise ValueError("单据 id 必须是正整数")
        if change.kind not in CHANGE_KINDS:
            raise ValueError(f"type 只能是 {'、'.join(CHANGE_KINDS)}")
        head = _present_row(change.head)
        lines = _present_lines(change.lines, change.kind)
        if head is None and lines is None:
            raise ValueError("没有要变更的内容")
        body = _common(call)
        body["type"] = change.kind
        body["id"] = call.doc_id
        if head is not None:
            body["head"] = head
        if lines is not None:
            body["lines"] = lines
        reason = _reason(change.kind, change.reason)
        if reason is not None:
            body["reason"] = reason
        return self.call("/v1/vouchers/change", with_key(body, idempotency_key))


def _reason(kind: str, reason: object) -> str | None:
    if reason is None:
        return None
    if kind != "dispatch":
        raise ValueError("只有发货单可以填写变更原因")
    if type(reason) is not str:
        raise ValueError("reason 必须是字符串")
    text = reason.strip()
    if not 1 <= len(text) <= REASON_MAX:
        raise ValueError(f"reason 长度必须在 1 到 {REASON_MAX} 之间")
    if any(ord(ch) < 32 or ord(ch) == 127 for ch in text):
        raise ValueError("reason 含有控制字符")
    return text
