"""凭证整理 /v1/co/gl/vouchers/compact 与总账选项修改 /v1/co/gl/options 的请求和响应。

字段名与桥一致，响应放行桥多给的字段。两条都只对桥配置为测试账套（testAccounts）的账套开放，写入走 U8 总账的 .NET 组件。
"""

from __future__ import annotations

import re
from typing import Literal

from pydantic import BaseModel, Field, StrictBool, StrictInt, StrictStr, field_validator

from u8co_api.co_doctext import TEST_ONLY_GATE
from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

GL_COMPACT_HELP = (
    "把一个期间未记账凭证的断号重新连续编号（同 U8 客户端「凭证整理」），经 U8 总账组件完成。\n\n"
    "**规则**\n"
    "- 每个凭证类别从本期已记账的最大号加 1 起连续编号；已记账凭证的号码不动\n"
    "- order：number（按原凭证号，缺省）、date（按制单日期）、audit（按审核日期，未审核取制单日期）\n"
    "- 现金流量、附件等总账数据和应收应付等模块记录的凭证号随之更新；外部业务号（coutno_id）不变\n"
    "- 存货核算的凭证号副本（IA_PZNo）不更新，与 U8 客户端相同\n"
    "- 没有反向操作；一次改号超过 2000 张时 409，请在 U8 客户端整理\n"
    "- dry_run：做完闸门和计划停在 U8 组件之前，detail.compact.signs 是每个类别会改号的张数\n\n"
    "**限制**\n" + TEST_ONLY_GATE + "\n"
    "**权限**\n"
    "- 功能权限 GL0202（凭证整理）；写入策略的 op 是 compact，放行 delete 不连带放行\n\n"
    "**错误**\n"
    "- 409 state_mismatch：桥未开写入串行（serializeWrites），不整理\n"
    "- 409 period_closed：该期间总账已结账\n"
    "- 409 state_mismatch：已启用凭证内控，或本期有重号凭证（detail.duplicates，最多 20 条）\n"
    "- 429 busy：有用户正在 U8 里填制凭证，稍后重试\n"
    "- 409 u8_rejected：U8 拒绝整理（说明里是 U8 的原文），没有改动\n"
    "- 504 outcome_unknown：先用 gl/vouchers/list 核对凭证号再决定是否重试"
)

GL_OPTIONS_HELP = (
    "修改总账选项（同 U8「总账 → 设置 → 选项」的保存），经 U8 总账组件按整份选项保存。\n\n"
    "**规则**\n"
    "- items 的键是 U8 总账选项名（reports/options sys_id=GL 返回的 name），1 到 30 项\n"
    "- 只收 U8 选项界面允许修改的项（bEnable=1）；多币种核算 IsUseMultiCurrency 和口令、密钥类的项不收\n"
    "- 总账启用日期 / 期间（如 dGLStartDatePeriod）和编码结构、级次类的项 409「该选项不能经接口修改」\n"
    "- 布尔型给 true / false，整数型给 int32 整数，其余给 0 到 50 个字母、数字、汉字、空格、点、连字符或下划线\n"
    "- 辅助核算自定义项（bcdefineass*）按登录年度保存\n"
    "- U8 每次整份保存，库里存成 1 / 0 的布尔选项会规整成 True / False\n"
    "- dry_run：校验完、取到 U8 的选项字典后停在保存之前，detail.options.items 是每项的原值和新值\n\n"
    "**限制**\n" + TEST_ONLY_GATE + "\n"
    "**权限**\n"
    "- 功能权限 GL010802（选项保存）；读选项仍是 reports/options（GL010801）\n\n"
    "**错误**\n"
    "- 400 bad_request：值不合该选项的类型（field 是 items.<选项名>）\n"
    "- 409 state_mismatch：选项不存在或不允许修改，或是多币种核算\n"
    "- 409 u8_rejected：U8 拒绝保存，没有改动\n"
    "- 504 outcome_unknown：先用 reports/options 核对再决定是否重试"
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
    renumbered: Scalar = Field(None, description="改了号的凭证张数")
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
