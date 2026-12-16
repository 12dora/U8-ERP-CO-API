"""期初结存单（stock_opening，库存期初，U8 单据类型 34）在 API 层的响应形状。
新增走 U8 官方 EAI 导入，每行一张单据（docs）；修改、审核、删除走 USERPCO，规则与闸门都在桥里。"""

from __future__ import annotations

from pydantic import BaseModel, ConfigDict, Field


class CoOpeningDoc(BaseModel):
    model_config = ConfigDict(extra="ignore")
    id: int = Field(description="新单据主键")
    code: str = Field(description="新单据编号（U8 自编）")
    line: int = Field(description="对应请求 lines 的下标，从 0 开始")
    wh: str = Field(description="仓库编码")
    inv: str = Field(description="存货编码")
    qty: float = Field(description="数量")
