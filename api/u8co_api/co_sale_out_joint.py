"""销售出库单修改（vouchers/update type=sale_out）的复合参数：dispatch（同一事务里变更来源发货单的表头日期和行数量）、
reverify（已审核的出库单同一事务里先弃审、改完再审核）、unverify（已审核的出库单同一事务里先弃审、改完不再审核，与 reverify 互斥）。
与桥 SaleOutJointReq 一致；别的类型带这些键 400。

API 层只查形状：dispatch.id、行的 line_id 是正整数，行不重复，iquantity 大于 0，ddate 是 yyyy-MM-dd，ddate 和 lines 至少给一个，
reason 同变更（1 到 120 字，不含控制字符）。
出库单是否参照这张发货单生成、发货单是否已审核、超发货单出库、库存不足、结账、记账、开票由桥和 U8 判断。
"""

from __future__ import annotations

import math
import re
from datetime import date

from pydantic import BaseModel, ConfigDict, Field, field_validator, model_validator

from u8co_api.co_line_cap import VOUCHER_LINES_MAX

from u8co_api.co_doctext import section

JOINT_KIND = "sale_out"
REASON_MAX = 120
_DAY = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}")
_ID_MAX = 2147483647

SALE_OUT_JOINT_HELP = section(
    "销售出库单改日期、加数量、带改发货单（同一事务）",
    (
        "来源为发货单的销售出库单：表头另收 ddate（yyyy-MM-dd，所在月份库存已结账 409 period_closed），"
        "行数量可以增加（库存选项不允许超发货单出库时超过发货数量 409 over_dispatch）",
        "dispatch：{id, ddate?, lines?: [{line_id, iquantity}], reason?}（ddate、lines 至少给一个），在同一个 U8 事务里变更这张"
        "出库单的来源发货单（已审核，同 vouchers/change）的表头日期和行数量；加数量的发货行和发货日期在出库单之前改，减数量的在之后改"
        "（U8 不允许发货数量低于已出库数量）。发货单原日期或新日期所在月份销售管理已结账 409 period_closed"
        "（U8 自己不拦）；出库日期早于发货单审核日期 U8 拒绝",
        "reverify: true：已审核的出库单在同一事务里先弃审、改完再审核，审核日期为登录日期；未审核的出库单照常修改、不审核。"
        "不带时已审核的出库单 409",
        "unverify: true：已审核的出库单在同一事务里先弃审、改完不再审核（留给仓库重新审核）；与 reverify 不能同时为 true",
        "任何一步被 U8 拒绝（库存不足 409 stock_shortage、超订单发货、发货数量低于已出库等）整笔回滚，出库单、发货单、"
        "现存量和各累计数都不变；U8 自行结束事务时 504 outcome_unknown",
    ),
)


class SaleOutJointLine(BaseModel):
    model_config = ConfigDict(extra="forbid")
    line_id: int = Field(..., gt=0, le=_ID_MAX, description="发货单明细主键 iDLsID")
    iquantity: int | float = Field(..., gt=0, description="改后的发货数量，大于 0")

    @field_validator("iquantity")
    @classmethod
    def _finite(cls, value: int | float) -> int | float:
        if isinstance(value, float) and not math.isfinite(value):
            raise ValueError("iquantity 必须是有限的数")
        return value


class SaleOutJointDispatch(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: int = Field(..., gt=0, le=_ID_MAX, description="来源发货单主键 DLID，须是这张出库单的来源")
    ddate: str | None = Field(None, description="发货单新日期 yyyy-MM-dd；与现日期相同时不改")
    lines: list[SaleOutJointLine] | None = Field(
        None,
        min_length=1,
        max_length=VOUCHER_LINES_MAX,
        description=f"要改数量的发货行，1 到 {VOUCHER_LINES_MAX} 行；只改日期时省略",
    )
    reason: str | None = Field(None, description="变更原因，去首尾空白后 1 到 120 字，不含控制字符")

    @model_validator(mode="after")
    def _checked(self) -> SaleOutJointDispatch:
        if self.ddate is not None:
            self.ddate = _day(self.ddate)
        if self.lines is None and self.ddate is None:
            raise ValueError("dispatch 至少要给 ddate 或 lines")
        seen = [line.line_id for line in self.lines or []]
        if len(seen) != len(set(seen)):
            raise ValueError("dispatch.lines 的明细行重复")
        if self.reason is not None:
            text = self.reason.strip()
            if not 1 <= len(text) <= REASON_MAX:
                raise ValueError(f"dispatch.reason 长度必须在 1 到 {REASON_MAX} 之间")
            if any(ord(ch) < 32 or ord(ch) == 127 for ch in text):
                raise ValueError("dispatch.reason 含有控制字符")
            self.reason = text
        return self


def _day(text: str) -> str:
    # 同桥 SaleOutJointReq.DateOf：去首尾空白后严格 yyyy-MM-dd。
    raw = text.strip()
    try:
        parsed = date.fromisoformat(raw) if _DAY.fullmatch(raw) else None
    except ValueError:
        parsed = None
    if parsed is None:
        raise ValueError("dispatch.ddate 必须是 yyyy-MM-dd")
    return parsed.isoformat()


def check_sale_out_joint(
    kind: str, dispatch: SaleOutJointDispatch | None, reverify: bool | None, unverify: bool | None = None
) -> None:
    """只有销售出库单的修改收 dispatch、reverify、unverify；reverify 与 unverify 不能同时为 true。"""
    if kind == JOINT_KIND:
        if reverify and unverify:
            raise ValueError("reverify 与 unverify 不能同时为 true")
        return
    if dispatch is not None:
        raise ValueError("只有销售出库单的修改收 dispatch")
    if reverify is not None:
        raise ValueError("只有销售出库单的修改收 reverify")
    if unverify is not None:
        raise ValueError("只有销售出库单的修改收 unverify")
