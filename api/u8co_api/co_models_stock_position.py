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
    "取消库存单据已指定的货位：整张单据，或按 line_id 只取消一行。单据本身、数量和审核状态不变。",
    (
        "用法",
        (
            "type：采购入库、其他入库、其他出库、产成品入库、材料出库、销售出库单；id 是单据主键",
            "line_id 可省；给了只取消该表体行（行主键 AutoID）的货位",
            "dry_run 为 true 时执行后回滚，不写库（rollback）",
        ),
    ),
    (
        "规则",
        (
            "走 U8 库存组件：删除货位记录、回写货位结存、清空表体行货位",
            "已审核、已记账的单据同样可以取消",
            "单据日期所在会计期间库存已结账时拒绝",
            "货位结存会变为负数时 U8 拒绝，整笔回滚",
            "单据锁与修改该单据相同；成功时响应 cleared 是删除的货位记录行数",
            "功能权限「取消货位」ST010813；数据权限按单据仓库和涉及行的存货",
            "写入分类 op=position_clear：放行 update、delete 不连带放行本接口",
        ),
    ),
    (
        "错误",
        (
            "400 bad_request：类型不支持，或 line_id 不是本单据的行",
            "404 not_found：单据不存在",
            "409 state_mismatch：单据（该行）没有指定货位，或仓库未启用货位管理",
            "409 period_closed：库存已结账的月份不能取消货位",
            "409 u8_rejected：U8 拒绝（如货位结存不允许为负），单据和货位记录保持原样",
            "504 outcome_unknown：U8 结束了事务且结果无法核对，先 load 核对",
        ),
    ),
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
