"""/v1/co/vouchers/view、/v1/co/meta/view 的请求和响应：按 U8 显示模板读取单据、显示模板结构（只读）。

字段名与桥一致，响应放行桥多给的字段。标签、顺序、值都取自账套（显示模板与卡片的显示视图），不写死任何业务含义。
"""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel, Field

from u8co_api.co_models import _ID_MAX, CoAuth, VoucherType
from u8co_api.co_models_gl import PASS, Scalar

VIEW_SUMMARY = "按显示模板读取单据"
VIEW_HELP = (
    "按 U8 客户端的显示模板读一张单据：模板上看得见的表头字段和表体列，标签、顺序取自模板，值取自显示视图；"
    "表体最多 500 行。"
)


class VoucherViewIn(CoAuth):
    type: VoucherType = Field(..., description="单据类型，同 vouchers/load")
    id: int = Field(..., gt=0, le=_ID_MAX, description="单据主键，1 到 2147483647，同 vouchers/load")

    def audit_ref(self) -> str:
        return f"{self.type}:{self.id}"


class VoucherViewOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到单据")
    type: Scalar = Field(None, description="单据类型")
    id: Scalar = Field(None, description="单据主键")
    code: Scalar = Field(None, description="单据编号（卡片的单号列），没有时为 null")
    vt_id: Scalar = Field(None, description="所用显示模板的模板号（U8 VT_ID）")
    vt_name: Scalar = Field(None, description="模板名（简体中文），没有时为 null")
    head: list[dict[str, Any]] | None = Field(
        None,
        description="表头字段，按版面顺序：name（小写字段名）、label（模板标题，可为 null）、value（值），"
        "枚举字段另有 display（枚举名，找不到为 null）",
    )
    columns: list[dict[str, Any]] | None = Field(None, description="表体列，按网格列序：name（小写）、label")
    lines: list[dict[str, Any]] | None = Field(
        None,
        description="表体行，按表体主键升序；每行只带 columns 里的键，枚举列直接给枚举名",
    )
    skipped: Scalar = Field(None, description="模板里可见、但显示视图里没有这一列而跳过的项数")
    truncated: Scalar = Field(None, description="表体超过 500 行时为 true，只给前 500 行")
    masked_fields: list[str] | None = Field(None, description="字段权限拒绝、因而不出现的字段名（小写）")


META_VIEW_SUMMARY = "读取显示模板结构"
META_VIEW_HELP = (
    "不读单据，列出一个单据类型的全部显示模板和每张模板上看得见的表头字段、表体列，供事先知道 vouchers/view 会给哪些字段；"
    "登录即可，不要求该类型的读取权限。"
)


class MetaViewIn(CoAuth):
    type: VoucherType = Field(..., description="单据类型，同 vouchers/view")

    def audit_ref(self) -> str:
        return self.type


class MetaViewOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到模板")
    type: Scalar = Field(None, description="单据类型")
    card: Scalar = Field(None, description="U8 卡片号（vouchers.CardNumber）")
    default_vt: Scalar = Field(None, description="卡片的缺省显示模板号（U8 VT_ID），没有时为 null")
    templates: list[dict[str, Any]] | None = Field(
        None,
        description="显示模板，缺省在前：vt_id、vt_name、head、columns、skipped；字段项为 name（小写）、label、enum（是否枚举）",
    )
    masked_fields: list[str] | None = Field(None, description="字段权限拒绝、因而不出现的字段名（小写）")
