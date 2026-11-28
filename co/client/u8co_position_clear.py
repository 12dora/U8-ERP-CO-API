"""取消货位 position_clear（vouchers/position_clear）：撤销库存单据整张或一行已指定的货位。混入 U8CoClient。

货位记录是否存在、期间是否结账、结存是否会为负由桥和 U8 判断。
"""

from __future__ import annotations

from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common
from co.client.u8co_idem import with_key

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

# 带货位台账的收发单据（桥 StockPosClear.KindNames）。
POSITION_CLEAR_KINDS = ("purchase_in", "other_in", "other_out", "product_in", "material_out", "sale_out")
_ID_MAX = 2147483647


class U8CoPositionClearMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def position_clear(
        self, call: U8Call, kind: str, line_id: int | None = None, idempotency_key: str | None = None
    ) -> dict[str, Any]:
        """call.doc_id 是单据主键；line_id 是表体行 AutoID，省略时取消整张单据的货位。"""
        if kind not in POSITION_CLEAR_KINDS:
            raise ValueError(f"type 只能是 {'、'.join(POSITION_CLEAR_KINDS)}")
        if not _is_id(call.doc_id):
            raise ValueError("单据 id 必须是正整数")
        if line_id is not None and not _is_id(line_id):
            raise ValueError("line_id 必须是正整数")
        body = _common(call)
        body["type"] = kind
        body["id"] = call.doc_id
        if line_id is not None:
            body["line_id"] = line_id
        return self.call("/v1/vouchers/position_clear", with_key(body, idempotency_key))


def _is_id(value: object) -> bool:
    return type(value) is int and 0 < value <= _ID_MAX
