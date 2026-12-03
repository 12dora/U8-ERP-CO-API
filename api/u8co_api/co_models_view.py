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
    "按 U8 客户端的显示模板读一张单据：模板上看得见的表头字段和表体列，标签、顺序取自模板，值取自卡片的显示视图"
    "（带存货名称、部门名称等名称列）。\n\n"
    "**规则**\n"
    "- 模板：单据表头记着自己的显示模板且属于本卡片时用它，否则用卡片的缺省显示模板。\n"
    "- 表头按版面行列排序，表体按网格列序；视图里没有的模板项跳过，个数在 skipped。\n"
    "- 枚举字段的表头项另带 display（枚举名），表体行直接给枚举名；布尔为 true / false，小数不补零，日期 yyyy-MM-dd。\n"
    "- 表体最多 500 行，超过时 truncated 为 true。\n"
    "- 只查数据库，不调用 U8 组件；权限同读取该单据，字段权限拒绝的字段不出现（列在 masked_fields）。\n\n"
    "**错误**\n"
    "- 该类型没有显示模板（卡片）：400 bad_request。\n"
    "- 单据不存在：404 not_found。\n"
    "- 越权：403 no_permission。"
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


META_VIEW_SUMMARY = "显示模板结构"
META_VIEW_HELP = (
    "不读单据，列出一个单据类型（U8 卡片）的全部显示模板，以及每张模板上看得见的表头字段和表体列"
    "（与 vouchers/view 同一取法、同样的顺序和标签），供调用方事先知道 vouchers/view 会给哪些字段。\n\n"
    "**规则**\n"
    "- 模板：卡片的显示模板（不含打印模板），缺省显示模板在第一张，其余按模板号升序。\n"
    "- 字段：模板上可见、且卡片显示视图里有这一列的项，表头按版面行列排序，表体按网格列序；"
    "跳过的项数在每张模板的 skipped。\n"
    "- enum 为 true 的字段，vouchers/view 会给枚举名（表头 display，表体直接给名）。\n"
    "- 只查数据库，不调用 U8 组件；登录即可，不要求该类型的读取权限；"
    "字段权限拒绝的字段不出现（列在 masked_fields）。\n\n"
    "**错误**\n"
    "- 该类型没有显示模板（卡片）：400 bad_request。"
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
        description="显示模板，缺省在前：vt_id、vt_name（简体中文，可为 null）、head（表头字段，按版面顺序）、"
        "columns（表体列，按网格列序）、skipped；字段为 name（小写）、label（模板标题，可为 null）、enum（是否枚举）",
    )
    masked_fields: list[str] | None = Field(None, description="字段权限拒绝、因而不出现的字段名（小写）")
