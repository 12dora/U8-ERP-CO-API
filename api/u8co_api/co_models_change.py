"""已审核单据变更 /v1/co/vouchers/change：发货单、销售订单、采购订单，与 U8 客户端「变更」相同，单据保持已审核。

请求体同 vouchers/update（字段名单、行操作、校验都复用 CoEditBaseIn；销售出库单的 dispatch、reverify 只在修改里），另收 reason（只有发货单）。响应同修改。
"""

from __future__ import annotations

from typing import Literal

from pydantic import Field, model_validator

from u8co_api.co_edit_code import refuse_change_code
from u8co_api.co_edit_pins import refuse_change_pins
from u8co_api.co_models_edit import CoEditBaseIn

CHANGE_KINDS = ("dispatch", "sale_order", "purchase_order")
REASON_MAX = 120

CHANGE_HELP = (
    "变更已审核的发货单、销售订单、采购订单，保存后仍为已审核。"
    "请求体同 vouchers/update（发货单表头 chdefineN、单号 cdlcode 除外）；未审核单据用 update，已关闭、他人锁定或审批流中的单据返回 409。"
)


class CoChangeIn(CoEditBaseIn):
    type: Literal["dispatch", "sale_order", "purchase_order"] = Field(  # type: ignore[assignment]
        ...,
        description="单据类型：dispatch 发货单、sale_order 销售订单、purchase_order 采购订单",
    )
    reason: str | None = Field(
        None,
        description="变更原因，只有发货单可填，去首尾空白后 1 到 120 字，不含控制字符",
    )

    @model_validator(mode="before")
    @classmethod
    def _no_head_extra(cls, data: object) -> object:
        # 发货单表头扩展自定义项（co_edit_pins）、单号 cdlcode（co_edit_code）只在修改时收。
        return refuse_change_code(refuse_change_pins(data))

    @model_validator(mode="after")
    def _reason(self) -> CoChangeIn:
        if self.reason is None:
            return self
        if self.type != "dispatch":
            raise ValueError("只有发货单可以填写变更原因")
        # 先去首尾空白再查长度（与桥、客户端一致）。
        text = self.reason.strip()
        if not 1 <= len(text) <= REASON_MAX:
            raise ValueError(f"reason 长度必须在 1 到 {REASON_MAX} 之间")
        if any(ord(ch) < 32 or ord(ch) == 127 for ch in text):
            raise ValueError("reason 含有控制字符")
        self.reason = text
        return self
