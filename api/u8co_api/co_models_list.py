"""单据列表 /v1/co/vouchers/list、现存量 /v1/co/stock/current 和货位流水 /v1/co/stock/position_moves。
按主键续读，watermark 用于增量。
"""

from __future__ import annotations

from typing import Annotated, Any, Literal

from pydantic import BaseModel, ConfigDict, Field, StrictBool, model_validator

from u8co_api.co_models import CoAuth, VoucherType
from u8co_api.co_models_arc import Ufts
from u8co_api.co_models_notes_read import NoteType  # 票据只读列表
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import PositionPrefix
from u8co_api.co_models_source import SOURCE_TYPE_DESC, SourceId, SourceKind, check_range_source

_ID_MAX = 2147483647
_SINCE = "只返回 ufts 大于该值的行。用上一轮第一页的 watermark"
_WATERMARK = "读取本页之前的 MIN_ACTIVE_ROWVERSION()-1。整轮读完后，将第一页的 watermark 作为下一轮的 changed_since"
Word = Annotated[str, Field(pattern=r"^[^\x00-\x1f\x7f]{1,60}$")]


class CoListFilter(BaseModel):
    """每个键追加一个条件。该类型没有对应列时桥返回 400。"""

    model_config = ConfigDict(extra="forbid")
    code: Word | None = Field(None, description="单据编号等于")
    code_from: Word | None = Field(None, description="单据编号下限，含")
    code_to: Word | None = Field(None, description="单据编号上限，含")
    date_from: str | None = Field(None, pattern=DATE, description="单据日期下限，yyyy-MM-dd，含当天")
    date_to: str | None = Field(None, pattern=DATE, description="单据日期上限，yyyy-MM-dd，含当天")
    cus_code: Word | None = Field(None, description="客户编码")
    ven_code: Word | None = Field(None, description="供应商编码")
    dep_code: Word | None = Field(None, description="部门编码；生产订单按行上的生产部门")
    person_code: Word | None = Field(None, description="业务员编码")
    wh_code: Word | None = Field(None, description="仓库编码；生产订单按行上的预入仓库")
    inventory: Word | None = Field(None, description="存货编码：明细里有这个存货的单据")
    source_type: SourceKind | None = Field(None, description=SOURCE_TYPE_DESC)
    source_id: SourceId | None = Field(None, description="来源单据主键")
    source_code: Word | None = Field(None, description="来源单据编号")
    maker: Word | None = Field(None, description="制单人")
    verified: bool | None = Field(None, description="true 只要已审核，false 只要未审核")
    closed: bool | None = Field(None, description="true 只要已关闭，false 只要未关闭")
    bom_type: Annotated[int, Field(strict=True, ge=1, le=2)] | None = Field(
        None, description="物料清单：1 标准 BOM（缺省），2 替代 BOM。其它类型不收"
    )
    red: bool | None = Field(None, description="true 只要红字，false 只要蓝字")

    @model_validator(mode="after")
    def _ranges(self) -> CoListFilter:
        check_range_source(self)
        return self


class CoVoucherListIn(CoAuth):
    # 合成一个 Literal，OpenAPI 里是一个平铺的 enum（不是 anyOf），客户端和 MCP 按同一份类型表校验。
    type: Literal[VoucherType, NoteType] = Field(
        ...,
        description="单据类型，与 /v1/co/vouchers/load 相同。总账凭证用 /v1/co/gl/vouchers/list。"
        "另收 ar_note / ap_note（应收 / 应付票据，只读，单张用 /v1/co/notes/get）",
    )
    filter: CoListFilter | None = Field(None, description="过滤条件，全部可省略")
    keys_only: bool | None = Field(None, description="为 true 时每行只返回 id、code 和 ufts，便于比对删除")
    changed_since: Ufts | None = Field(
        None,
        description="只返回表头或明细 ufts 大于该值的单据。用上一轮第一页的 watermark",
    )
    after: int | None = Field(None, ge=0, le=_ID_MAX, description="上一页响应的 next（最后一个主键），按主键续读")
    limit: int | None = Field(None, ge=1, le=500, description="每页条数，1 到 500，缺省 100")


class CoStockIn(CoAuth):
    wh: Word | None = Field(None, description="仓库编码")
    inv: Word | None = Field(None, description="存货编码")
    batch: Word | None = Field(None, description="批号")
    nonzero: StrictBool | None = Field(
        None,
        description="为 true 时仅返回现存量不为 0 的行，缺省 false。带 changed_since 时同样过滤；如需接收变为 0 的行（镜像现存量），请省略此参数",
    )
    changed_since: Ufts | None = Field(None, description=_SINCE)
    after: int | None = Field(None, ge=0, le=_ID_MAX, description="上一页响应的 next（CurrentStock.AutoID）")
    limit: int | None = Field(None, ge=1, le=500, description="每页条数，1 到 500，缺省 100")


class CoStockMovesIn(CoAuth):
    wh: Word | None = Field(None, description="仓库编码")
    position: PositionPrefix | None = Field(None, description="货位编码前缀（含下级货位）")
    inv: Word | None = Field(None, description="存货编码")
    batch: Word | None = Field(None, description="批号")
    doc_type: VoucherType | None = Field(None, description="来源单据类型，只接受库存单据类型")
    doc_id: int | None = Field(None, ge=1, le=_ID_MAX, description="来源单据主键，要和 doc_type 一起使用")
    date_from: str | None = Field(None, pattern=DATE, description="记录日期下限，yyyy-MM-dd，含当天")
    date_to: str | None = Field(None, pattern=DATE, description="记录日期上限，yyyy-MM-dd，含当天")
    changed_since: Ufts | None = Field(None, description=_SINCE)
    after: int | None = Field(None, ge=0, le=_ID_MAX, description="上一页响应的 next（InvPosition.AutoID）")
    limit: int | None = Field(None, ge=1, le=500, description="每页条数，1 到 500，缺省 100")

    @model_validator(mode="after")
    def _checked(self) -> CoStockMovesIn:
        if self.doc_id is not None and self.doc_type is None:
            raise ValueError("doc_id 要和 doc_type 一起使用")
        if self.date_from and self.date_to and self.date_from > self.date_to:
            raise ValueError("date_from 不能晚于 date_to")
        return self


class CoVoucherListOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到列表")
    type: Scalar = Field(None, description="单据类型")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="按主键排序的单据表头：id、code、doc_date、maker、verified、closed、red、ufts 等，各类型另有附加列，见接口页。"
        "keys_only 时只有 id、code、ufts；ufts 和金额是字符串",
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页省略")
    watermark: Scalar = Field(None, description=_WATERMARK)


class CoStockOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到现存量")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="按 CurrentStock.AutoID 排序：id、wh_code、inv_code、inv_unit、batch、qty 等；"
        "qty_available 按 U8 可用量公式，待入出只在库存选项打开时计入",
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页省略")
    watermark: Scalar = Field(None, description=_WATERMARK)


class CoStockMovesOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到货位流水")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="按 InvPosition.AutoID 排序：id、doc_type、doc_id、line_id、date、direction、wh_code、position、"
        "inv_code、batch、qty、qty_aux、handler、ufts 等，见接口页",
    )
    next: Scalar = Field(None, description="下一页的 after。最后一页省略")
    watermark: Scalar = Field(None, description=_WATERMARK)
