"""参照多张来源单据生单（vouchers/generate，正文 sources 代替 id + lines）。混入 U8CoClient。

目标与来源见 MULTI_SOURCES：销售发票参照发货单 / 退货单，发货单参照销售订单，采购发票参照采购入库单 / 采购订单，
采购入库单参照采购订单 / 到货单 / 来料检验单，到货单参照采购订单，材料出库单参照生产订单，
产成品入库单参照产品检验单 / 产品不良品处理单 / 生产订单。

sources 每项 {id: 来源单据主键, lines: [...]}，行形状同 generate_voucher 的 lines（source_line_id、quantity，另可带 cmemo、
cdefine22–37 和表体扩展自定义项 cbdefineN；入库、出库单的行可带 cposition 或 positions）。1 到 200 张、id 不重复，
合计行数上限由桥按 maxLines 校验。同一客户（供应商）、业务类型、币种、汇率，销售发票另须同表头税率，发货单另须同销售类型、部门、业务员、付款与收货条件，数量不超过来源剩余：由桥查库核对。
只有一张来源单时也可以用 generate_voucher（id + lines），两者在桥上是同一条路径。
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common
from co.client.u8co_idem import with_key
from co.client.u8co_rows import _present_row, _rows

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

_ID_MAX = 2147483647
_MAX_SOURCES = 200
# 目标类型 → 可用的来源类型，第一个是缺省（同桥 GenSourceTargets）。
MULTI_SOURCES = {
    "sale_invoice": ("dispatch", "sale_return"),
    "dispatch": ("sale_order",),
    "purchase_invoice": ("purchase_in", "purchase_order"),
    "purchase_in": ("purchase_order", "arrival", "qm_incoming_check", "purchase_return", "qm_incoming_reject"),
    "arrival": ("purchase_order",),
    "purchase_return": ("arrival", "purchase_order"),
    "arrival_reject": ("arrival",),
    "material_out": ("production_order",),
    "product_in": ("qm_product_check", "qm_product_reject", "production_order"),
    "purchase_order": ("purchase_requisition",),
}


@dataclass(frozen=True)
class InvoiceSources:
    """sources：[{"id": 来源单据主键, "lines": [...]}, ...]；head 同 generate_voucher；kind 是目标类型。"""

    sources: Any
    head: Any = None
    source_type: str = ""
    kind: str = "sale_invoice"


def invoice_body(call: U8Call, draft: InvoiceSources) -> dict[str, Any]:
    allowed = MULTI_SOURCES.get(draft.kind)
    if allowed is None:
        raise ValueError(f"{draft.kind} 不支持多来源生单，sources 只用于 {'、'.join(MULTI_SOURCES)}")
    if draft.source_type and draft.source_type not in allowed:
        raise ValueError(f"{draft.kind} 用 sources 时 source_type 只能省略或是 {'、'.join(allowed)}")
    body = _common(call)
    body["type"] = draft.kind
    if draft.source_type:
        body["source_type"] = draft.source_type
    head = _present_row(draft.head)
    if head is not None:
        body["head"] = head
    body["sources"] = _sources(draft.sources, draft.kind)
    return body


def _sources(raw: object, kind: str) -> list[dict[str, Any]]:
    if not isinstance(raw, (list, tuple)) or not 1 <= len(raw) <= _MAX_SOURCES:
        raise ValueError(f"sources 必须是 1 到 {_MAX_SOURCES} 张来源单据")
    out: list[dict[str, Any]] = []
    seen: set[int] = set()
    for item in raw:
        if not isinstance(item, dict) or set(item) != {"id", "lines"}:
            raise ValueError("sources 的每一项只能有 id 和 lines")
        doc = item["id"]
        if type(doc) is not int or not 1 <= doc <= _ID_MAX:
            raise ValueError("sources 的 id 必须是正整数")
        if doc in seen:
            raise ValueError("来源单据重复")
        seen.add(doc)
        lines = _rows(item["lines"], kind=kind)
        out.append({"id": doc, "lines": lines})
    return out


class U8CoInvoiceMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def generate_invoice_from_dispatches(
        self, call: U8Call, draft: InvoiceSources, idempotency_key: str | None = None
    ) -> dict[str, Any]:
        """一张销售发票参照多张发货单；其他目标用 generate_from_sources。"""
        return self.generate_from_sources(call, draft, idempotency_key)

    def generate_from_sources(
        self, call: U8Call, draft: InvoiceSources, idempotency_key: str | None = None
    ) -> dict[str, Any]:
        """一张单据（draft.kind）参照多张来源；call.doc_id 不用（来源 id 在 sources 里）。响应另有 source_ids。"""
        return self.call("/v1/vouchers/generate", with_key(invoice_body(call, draft), idempotency_key))
