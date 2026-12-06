"""已审核单据变更 /v1/co/vouchers/change：发货单、销售订单、采购订单，与 U8 客户端「变更」相同，单据保持已审核。

请求体同 vouchers/update（字段名单、行操作、校验都复用 CoUpdateIn），另收 reason（只有发货单）。响应同修改。
"""

from __future__ import annotations

from typing import Literal

from pydantic import Field, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_edit_pins import refuse_change_pins
from u8co_api.co_models_edit import CoUpdateIn

CHANGE_KINDS = ("dispatch", "sale_order", "purchase_order")
REASON_MAX = 120

CHANGE_HELP = op_doc(
    "变更已审核的发货单、销售订单、采购订单，保存后单据仍为已审核。",
    (
        "用法",
        (
            "请求体同 vouchers/update：head、lines 至少一个非空，行 op 为 add、update、delete，可改字段与修改相同，"
            "但发货单表头扩展自定义项 chdefineN 不收（400 不能修改字段）",
            "发货单可以增加数量；新增行的规则同修改",
            "reason 只有发货单可填（1 到 120 字），写入变更原因；销售订单、采购订单填写返回 400",
            "未审核的单据用 vouchers/update 修改",
            "单据锁、幂等键、预演（rollback）同 vouchers/update",
        ),
    ),
    (
        "限制",
        (
            "关闭、他人锁定、审批流控制的单据不能变更；要改或删的行已关闭时不能变更",
            "采购订单：改后的数量不能小于该行已到货、已入库、已开票数量中的最大值，有这些数量的行不能删除",
            "不写变更历史表（U8 的变更历史选项未开启时客户端也不写）",
            "写入分类 (单据类型, change)：放行 update 不连带放行变更",
        ),
    ),
    (
        "错误",
        (
            "409 state_mismatch：单据未审核（请用修改）、已关闭、行已关闭，或采购订单数量低于已到货 / 已入库 / 已开票",
            "409 u8_rejected：U8 拒绝保存，如发货单数量小于已出库、销售订单数量小于已发货；或保存后单据不再是已审核",
            "409 workflow_enabled：单据在审批流中",
            "504 outcome_unknown：U8 已保存但回读失败，先读取核对再决定是否重试",
        ),
    ),
)


class CoChangeIn(CoUpdateIn):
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
        return refuse_change_pins(data)  # 发货单表头扩展自定义项只在修改时收（co_edit_pins）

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
