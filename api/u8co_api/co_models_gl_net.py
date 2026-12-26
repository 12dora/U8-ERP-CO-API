"""凭证整理 /v1/co/gl/vouchers/compact 与总账选项修改 /v1/co/gl/options 的请求和响应。

字段名与桥一致，响应放行桥多给的字段。两条都只对桥配置为测试账套（testAccounts）的账套开放，写入走 U8 总账的 .NET 组件。
"""

from __future__ import annotations

import re
from typing import Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, StrictStr, field_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

GL_COMPACT_HELP = (
    "将一个期间未记账凭证的断号重新连续编号（同 U8「凭证整理」），已记账凭证的号码不变。默认关闭，"
    "仅对测试账套开放；没有反向操作，一次改号超过 2000 张时 409。"
)

GL_OPTIONS_HELP = (
    "修改总账选项（同 U8「总账 → 设置 → 选项」），items 是选项名到值，1 到 "
    "30 项，整份选项一并保存。默认关闭，仅对测试账套开放；启用日期、编码结构等选项不可改。"
)

_NAME = re.compile(r"^[A-Za-z][A-Za-z0-9_]{0,63}$")
OPTIONS_MAX = 30


class GlCompactIn(CoAuth):
    fiscal_year: StrictInt | None = Field(
        None, ge=1900, le=9999, description="会计年度，缺省为登录日期（date）的年份；给了必须是它"
    )
    period: StrictInt = Field(..., ge=1, le=12, description="会计期间，1 到 12")
    order: Literal["number", "date", "audit"] = Field(
        "number", description="排序：number 按原凭证号（缺省），date 按制单日期，audit 按审核日期"
    )
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        month = f"{self.fiscal_year}-{self.period}" if self.fiscal_year else str(self.period)
        return f"{month}-{self.order}"


class GlCompactSignOut(BaseModel):
    model_config = PASS
    sign: Scalar = Field(None, description="凭证类别字")
    renumbered: Scalar = Field(None, description="已重排编号的凭证张数")
    last_no: Scalar = Field(None, description="整理后该类别未记账凭证的最大号")


class GlCompactOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    fiscal_year: Scalar = Field(None, description="会计年度")
    period: Scalar = Field(None, description="会计期间")
    order: Scalar = Field(None, description="排序：number、date 或 audit")
    signs: list[GlCompactSignOut] | None = Field(None, description="有未记账凭证的各凭证类别")


class GlOptionsIn(CoAuth):
    items: dict[str, StrictBool | StrictInt | StrictStr] = Field(
        ...,
        min_length=1,
        max_length=OPTIONS_MAX,
        description="要改的总账选项 {选项名: 值}，1 到 30 项；布尔型 true / false，整数型整数，其余字符串",
    )
    dry_run: DryRunFlag = False

    @field_validator("items")
    @classmethod
    def _names(cls, items: dict[str, bool | int | str]) -> dict[str, bool | int | str]:
        seen: set[str] = set()
        for name in items:
            if not _NAME.match(name):
                raise ValueError("选项名必须是 U8 总账选项的英文名（字母开头，字母、数字或下划线）")
            if name.lower() in seen:
                raise ValueError(f"选项 {name} 重复（不区分大小写）")
            seen.add(name.lower())
        return items

    def audit_ref(self) -> str:
        names = sorted(self.items)
        more = f"+{len(names) - 1}" if len(names) > 1 else ""
        return f"{names[0]}{more}"


class GlOptionsOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    saved: Scalar = Field(None, description="保存的选项项数")
    items: dict[str, bool | int | str] | None = Field(
        None, description="回读的各项：布尔型 bool，整数型 int，其余字符串"
    )
