"""待制单清单 /v1/co/reports/arap_pending_vouchers 和系统选项 /v1/co/reports/options 的请求和响应。

校验规则与桥的 ReportsArapPendReq、ReportsOptionsReq 一致，响应放行桥多给的字段。金额是数字（本币，两位小数）。
"""

from __future__ import annotations

import datetime as dt
from typing import Any, Literal

from pydantic import BaseModel, Field, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import PAGE, op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import _AFTER, _NEXT, After, Word, _real_date

_MAX_DAYS = 366
_DB = "只查数据库，不调用 U8 组件"

PENDING_SUMMARY = "待制单清单"
PENDING_DOC = op_doc(
    "列出应收（flag=AR）或应付（flag=AP）已审核登记、还没有生成凭证的单据、往来处理批次和核销批次。",
    (
        "用法",
        (
            "登记日期 date_from / date_to（含两端），缺省为登录月份，区间不超过 366 天",
            "单据按未制单明细中最早的登记日期归入区间，金额为整张单据的未制单金额",
            "kind：bill 单据、process 往来处理、writeoff 核销；缺省全部。partner 按客户或供应商编码筛选",
            "按登记日期、类别、单号或批次号升序；" + PAGE,
            "单据行把 flag、kind（作 type）、id 传给 arap/voucher",
            "批次行把 flag、cancel_no（放进 cancel_nos）传给 arap/process/voucher；同类批次可合并，汇兑损益另带 pl_code",
        ),
    ),
    (
        "规则",
        (
            "voucherable 为 true 时 route 是制单接口；false 时 route 为 null，reason 说明原因",
            "核销批次暂不支持制单，只列出",
            "常见的其他原因：单据或处理类型不支持、外币、红字、现结、登记期间已结账、只对测试账套开放的处理",
            "voucherable 不检查制单日期：voucher_date 须在登录年度内，该期间总账和应收（应付）未结账",
            "counts 按类别给出整个筛选范围内的行数，与翻页无关；只含本次请求的类别",
            "按往来单位筛选时不列计提坏账（没有往来单位）",
            "判断不加锁，只是查询时刻的快照",
            _DB,
        ),
    ),
    (
        "权限",
        (
            "功能权限：应收生成凭证列表查询 AR0402，应付 AP0402",
            "数据权限按客户或供应商（部门、业务员有值时一并检查）；整张单据或整批的行都有权限才列出",
        ),
    ),
)

OPTIONS_SUMMARY = "系统选项"
OPTIONS_DOC = op_doc(
    "按子系统读取 U8 的系统选项：选项名、标题、类型、原始值和缺省值。",
    (
        "用法",
        (
            "sys_id：GL（缺省）、AR、AP、SA、PU、ST、IA、CA",
            "names 只取指定的选项名，1 到 200 个；缺省全部",
            "fiscal_year 给出时只读该年度的分年度选项；不给时读当前选项",
            "一次返回全部结果，不分页",
        ),
    ),
    (
        "规则",
        (
            "value、default 是库里的原始文本，不做类型转换；布尔值写法不统一（如 True、false、1、0）",
            "value 为空时 U8 界面按 default 显示",
            "口令、密钥类选项的 value、default 为 null，并标 redacted",
            "界面上隐藏的选项（visible 为 false）也返回",
            _DB,
        ),
    ),
    (
        "权限",
        (
            "功能权限为所选子系统的选项查询：GL010801、AR0808、AP0808、SA0201、PU0205、ST0000001、IA000001、CA010101",
        ),
    ),
)


class ArapPendingVouchersIn(CoAuth):
    flag: Literal["AR", "AP"] = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    date_from: str | None = Field(None, pattern=DATE, description="登记日期下限 yyyy-MM-dd（含）。缺省为登录月份首日")
    date_to: str | None = Field(None, pattern=DATE, description="登记日期上限 yyyy-MM-dd（含）。缺省为登录月份末日")
    kind: Literal["bill", "process", "writeoff"] | None = Field(
        None, description="类别：bill 单据、process 往来处理、writeoff 核销。缺省全部"
    )
    partner: Word | None = Field(None, description="客户或供应商编码等于")
    after: After | None = Field(None, description=_AFTER)
    limit: StrictInt | None = Field(None, ge=1, le=200, description="每页行数，1 到 200，缺省 50")

    @field_validator("date_from", "date_to")
    @classmethod
    def _dates(cls, value: str | None) -> str | None:
        value = _real_date(value)
        if value is not None and not "1900" <= value[:4] <= "2099":
            raise ValueError("日期超出可查询的年度")
        return value

    @model_validator(mode="after")
    def _range(self) -> ArapPendingVouchersIn:
        if self.date_from is None or self.date_to is None:
            return self
        days = (dt.date.fromisoformat(self.date_to) - dt.date.fromisoformat(self.date_from)).days + 1
        if days < 1:
            raise ValueError("date_from 不能晚于 date_to")
        if days > _MAX_DAYS:
            raise ValueError("登记日期区间不能超过 366 天")
        return self


class ArapPendingVouchersOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    flag: Scalar = Field(None, description="AR 或 AP")
    date_from: Scalar = Field(None, description="实际查询的登记日期下限")
    date_to: Scalar = Field(None, description="实际查询的登记日期上限")
    next: Scalar = Field(None, description=_NEXT)
    counts: dict[str, Any] | None = Field(
        None, description="整个筛选范围内各类别的行数：bill、process、writeoff（只含请求的类别）"
    )
    items: list[dict[str, Any]] | None = Field(
        None,
        description="每张单据或每个批次一项：class（bill / process / writeoff）、vouch_type（单据类型，批次为 null）、"
        "proc_style（处理类型，单据为 null）、kind 和 id（arap/voucher 的 type 和 id；批次或不支持的类型为 null）、"
        "cancel_no（批次号，单据为 null）、code（单号或批次号）、partner（涉及多个往来单位时为 null）、reg_date、"
        "period、amount（本币；汇兑损益是往来余额调整额）、voucherable、route（arap/voucher、arap/process/voucher "
        "或 null）、reason（不能制单的原因，否则 null）",
    )


class OptionsIn(CoAuth):
    sys_id: Literal["GL", "AR", "AP", "SA", "PU", "ST", "IA", "CA"] | None = Field(
        None, description="子系统。缺省 GL"
    )
    names: list[Word] | None = Field(None, min_length=1, max_length=200, description="只取这些选项名，1 到 200 个")
    fiscal_year: StrictInt | None = Field(
        None, ge=2000, le=2099, description="给出时只读该年度的分年度选项；缺省读当前选项"
    )


class OptionsOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    sys_id: Scalar = Field(None, description="子系统")
    fiscal_year: Scalar = Field(None, description="分年度选项的年度；当前选项为 null")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="每个选项一项：name、id、caption（U8 标题）、type、value、default（原始文本，可能为 null）、"
        "visible、enabled；口令、密钥类另有 redacted=true 且 value、default 为 null",
    )
