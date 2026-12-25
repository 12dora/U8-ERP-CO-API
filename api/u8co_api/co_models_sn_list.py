"""序列号状态 /v1/co/stock/serials 和单个序列号的单据历史 /v1/co/stock/serial_history。"""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel, Field, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import PASS, Scalar
from u8co_api.co_models_list import Word
from u8co_api.co_models_reports import PositionPrefix

_ID_MAX = 2147483647
# 单据历史的游标：41 位数字。
_CURSOR = r"^[0-9]{41}$"


class CoStockSerialsIn(CoAuth):
    sn: Word | None = Field(None, description="序列号等于")
    sn_prefix: Word | None = Field(None, description="序列号前缀，和 sn 只能给一个")
    inv: Word | None = Field(None, description="存货编码")
    wh: Word | None = Field(None, description="仓库编码")
    position: PositionPrefix | None = Field(None, description="货位编码前缀（含下级货位）")
    batch: Word | None = Field(None, description="批号")
    state: int | None = Field(None, ge=0, le=15, strict=True, description="U8 序列号状态 0 到 15，名称见接口页")
    after: int | None = Field(None, ge=0, le=_ID_MAX, strict=True, description="上一页响应的 next（ST_SNState.AutoID）")
    limit: int | None = Field(None, ge=1, le=500, strict=True, description="每页条数，1 到 500，缺省 100")

    @model_validator(mode="after")
    def _one_sn(self) -> CoStockSerialsIn:
        if self.sn is not None and self.sn_prefix is not None:
            raise ValueError("sn 和 sn_prefix 只能给一个")
        return self


class CoStockSerialHistoryIn(CoAuth):
    sn: Word = Field(..., description="序列号，整串相等")
    inv: Word | None = Field(None, description="存货编码；同一序列号用于多个存货时用它区分")
    after: str | None = Field(None, pattern=_CURSOR, description="上一页响应的 next，原样传回")
    limit: int | None = Field(None, ge=1, le=500, strict=True, description="每页条数，1 到 500，缺省 100")


class CoStockSerialsOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到序列号")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="按 ST_SNState.AutoID 排序：id、sn、inv_code、wh_code、position、batch、state、state_name 等，见接口页",
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页省略")


class CoStockSerialHistoryOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到单据历史")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="按单据日期排列的序列号明细：source、vouch_type、doc_type、doc_id、line_id、doc_code、doc_date、"
        "inv_code、wh_code、position、batch 等，见接口页",
    )
    next: Scalar = Field(None, description="下一页游标，原样放进 after。最后一页省略")
