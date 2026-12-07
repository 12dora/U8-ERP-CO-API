"""取消货位 /v1/co/vouchers/position_clear：撤销库存单据整张或一行已指定的货位，单据本身保留。

校验与桥 StockPosClear 一致：类型只收带货位台账的收发单据，line_id 是表体行主键。
"""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, ConfigDict, Field, StrictInt

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import _ID_MAX, CoAuth
from u8co_api.co_models_dry import DryRunFlag

# 桥 StockPosClear.KindNames。
PositionClearType = Literal["purchase_in", "other_in", "other_out", "product_in", "material_out", "sale_out"]

POSITION_CLEAR_SUMMARY = "取消单据货位"
POSITION_CLEAR_HELP = op_doc(
    "取消库存单据已指定的货位：整张单据，或按 line_id 只取消一行；单据本身、数量和审核状态不变，库存已结账的月份不能取消。"
)


class VoucherPositionClearIn(CoAuth):
    type: PositionClearType = Field(..., description="单据类型：带货位的库存收发单据")
    id: int = Field(..., gt=0, le=_ID_MAX, description="单据主键，1 到 2147483647")
    line_id: StrictInt | None = Field(
        None, gt=0, le=_ID_MAX, description="表体行主键 AutoID；省略时取消整张单据的货位"
    )
    dry_run: DryRunFlag = False


class VoucherPositionClearOut(BaseModel):
    model_config = ConfigDict(extra="ignore")
    ok: bool = Field(description="是否已取消")
    type: str = Field(description="单据类型")
    id: int = Field(description="单据主键")
    code: str = Field(description="单据号")
    line_id: int | None = Field(None, description="按行取消时的表体行主键；整张单据时省略")
    cleared: int = Field(description="删除的货位记录行数")
