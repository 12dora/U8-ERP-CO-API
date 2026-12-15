"""待制单清单 /v1/co/reports/arap_pending_vouchers 和系统选项 /v1/co/reports/options 的请求和响应。

校验规则与桥的 ReportsArapPendReq、ReportsOptionsReq 一致，响应放行桥多给的字段。金额是数字（本币，两位小数）。
"""

from __future__ import annotations

import datetime as dt
from typing import Any, Literal

from pydantic import BaseModel, Field, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_arap import ArapFlag
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import _AFTER, _NEXT, After, Word, _real_date

_MAX_DAYS = 366

PENDING_SUMMARY = "列出待制单清单"
PENDING_DOC = op_doc(
    "列出应收（AR）或应付（AP）已审核登记、还没有生成凭证的单据和往来处理批次，每行带制单接口的入参；核销批次只列出，暂不支持制单。"
)

OPTIONS_SUMMARY = "读取系统选项"
OPTIONS_DOC = op_doc("按子系统读取 U8 系统选项：选项名、标题、类型、原始值和缺省值；口令、密钥类选项不返回值。")


class ArapPendingVouchersIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    date_from: str | None = Field(None, pattern=DATE, description="登记日期下限 yyyy-MM-dd（含）。缺省登录月份首日；与上限相差不超过 366 天")
    date_to: str | None = Field(None, pattern=DATE, description="登记日期上限 yyyy-MM-dd（含）。缺省登录月份末日；与下限相差不超过 366 天")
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
        description="每张单据或批次一项：class、kind、id、cancel_no、code、partner、reg_date、period、amount、"
        "voucherable、route（制单接口）、reason（不能制单的原因）",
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
        description="每个选项一项：name、id、caption、type、value、default（原始文本）、visible、enabled；"
        "口令、密钥类 value、default 为 null 并标 redacted",
    )
    writeoff_by_line: bool | None = Field(
        None,
        description="仅 sys_id 为 AR、AP：核销方式为按行核销（应收 iGatherVertStyle、应付 iDealVertStyle 为 3），"
        "arap/writeoff 的 line_id 按行落账；false 时只收与按行先后分摊相同的按行项。按当前选项，不看 fiscal_year、names",
    )
