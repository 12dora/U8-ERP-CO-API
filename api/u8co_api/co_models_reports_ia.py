"""存货核算账表 /v1/co/reports/ia_journal、ia_ledger、ia_en_summary 的请求和响应。字段名与桥一致，响应放行桥多给的字段。

数量是数字（六位小数），金额是数字（本币，两位小数），单位成本是数字（六位小数）。after 是桥给的不透明游标，原样传回。
"""

from __future__ import annotations

from typing import Annotated, Any

from pydantic import BaseModel, Field, StrictBool, StrictInt, field_validator, model_validator

from u8co_api.co_doctext import PAGE, op_doc
from u8co_api.co_models import CoAuth
from u8co_api.co_models_gl import DATE, PASS, Scalar
from u8co_api.co_models_reports import After, Word, _periods, _real_date

# 与桥一致：去掉首尾空白后不能为空，不含控制字符。
_TEXT = r"^[^\x00-\x1f\x7f-\x9f]*[^\s\x00-\x1f\x7f-\x9f][^\x00-\x1f\x7f-\x9f]*$"
WhCode = Annotated[str, Field(max_length=10, pattern=_TEXT)]
CusCode = Annotated[str, Field(max_length=20, pattern=_TEXT)]
BusType = Annotated[str, Field(max_length=12, pattern=_TEXT)]
VouType = Annotated[str, Field(max_length=4, pattern=_TEXT)]

_NEXT = "下一页的 after。最后一页为 null"
_AFTER = "上一页响应的 next，原样传回；翻页时其他条件保持不变"
_LIMIT = "每页条数，1 到 1000，缺省 200"
_DB = "只查数据库，不调用 U8 组件"
_UNITS = "数量为数字（六位小数），金额为数字（本币，两位小数）"
_MASK = "操作员的字段权限禁止查看金额时，金额和单价置空并列在 masked_fields，数量照给"
_PERIODS = "fiscal_year、period_from、period_to 必填；期间是存货核算的记账期间，单据日期可能不在该月"

IA_JOURNAL_SUMMARY = "存货流水账"
IA_JOURNAL_DOC = op_doc(
    "按记账期间列出存货核算已记账的收发明细。",
    (
        "用法",
        (
            _PERIODS,
            "不指定 inv 时一次只能查一个期间（period_from 与 period_to 相同）；指定 inv 时可以跨期间",
            "date_from、date_to 在所选期间内再按单据日期筛选",
            "按期间、单据日期、记录号排序；" + PAGE,
        ),
    ),
    (
        "规则",
        (
            "只含已记账的记录；未记账单据见 ia_anomalies 的 unbooked",
            "指定 inv 且没有带 vou_type、date_from、date_to 时，每行给出结存数量 balance 和结存金额 balance_amt"
            "（从年初结存起累计）；其他情况不给结存",
            "totals 是过滤范围内全部记录的行数和收发合计，与翻页无关",
            "数据权限：存货、仓库；" + _MASK,
            _UNITS,
            _DB,
        ),
    ),
)

IA_LEDGER_SUMMARY = "存货明细账"
IA_LEDGER_DOC = op_doc(
    "查一个存货若干记账期间的收发明细，带期初结存和逐行结存的数量、金额。",
    (
        "用法",
        (
            "inv 必填；" + _PERIODS,
            "wh、batch 缩小范围，期初、合计和结存按同样的条件计算",
            "按期间、单据日期、记录号排序；" + PAGE,
        ),
    ),
    (
        "规则",
        (
            "opening 是 period_from 之前的结存（含年初结存），carry 是本页第一行之前的结存，"
            "closing 是期末结存（只在最后一页给出）；period_in_*、period_out_* 是所选期间全部记录的收发合计",
            "只含已记账的记录",
            "数据权限：没有该存货的权限时拒绝；没有权限的仓库不列示，也不计入期初、合计和结存。" + _MASK,
            _UNITS,
            _DB,
        ),
    ),
)

IA_EN_SUMMARY_SUMMARY = "发出商品汇总表"
IA_EN_SUMMARY_DOC = op_doc(
    "按存货、仓库、客户汇总发出商品账若干记账期间的期初、借方、贷方、期末数量和金额。",
    (
        "用法",
        (
            _PERIODS,
            "by_wh、by_customer 缺省 true，为 false 时不按仓库、客户分行（对应编码和名称为 null）",
            "inv、wh、customer、bus_type（业务类型名称，如普通销售）缩小范围",
            "nonzero 缺省 true：不列期初、借方、贷方全为 0 的行",
            "按存货、仓库、客户编码排序；" + PAGE,
        ),
    ),
    (
        "规则",
        (
            "in 是本期借方（发出），out 是本期贷方（结转、冲回），closing = opening + in_qty − out_qty，金额同理",
            "sale_costing 是账套的销售成本核算方式；按销售出库单核算的账套没有发出商品账，items 为空",
            "totals 是过滤范围内全部分组行的合计，与翻页无关",
            "数据权限：存货、仓库、客户；" + _MASK + "，此时 nonzero 只按数量判断",
            _UNITS,
            _DB,
        ),
    ),
)


class _IaIn(CoAuth):
    fiscal_year: StrictInt = Field(..., ge=2000, le=2099, description="会计年度，2000 到 2099")
    period_from: StrictInt = Field(..., ge=1, le=12, description="起始记账期间，1 到 12")
    period_to: StrictInt = Field(..., ge=1, le=12, description="截止记账期间，1 到 12，不小于 period_from")
    wh: WhCode | None = Field(None, description="仓库编码等于")
    after: After | None = Field(None, description=_AFTER)
    limit: StrictInt | None = Field(None, ge=1, le=1000, description=_LIMIT)

    @model_validator(mode="after")
    def _range(self) -> _IaIn:
        _periods(self.period_from, self.period_to)
        return self


class IaJournalIn(_IaIn):
    inv: Word | None = Field(None, description="存货编码等于。跨期间查询时必填")
    vou_type: VouType | None = Field(None, description="单据类型代码（U8 单据类型，如 01、11），1 到 4 个字符")
    date_from: str | None = Field(None, pattern=DATE, description="单据日期下限 yyyy-MM-dd（含）")
    date_to: str | None = Field(None, pattern=DATE, description="单据日期上限 yyyy-MM-dd（含）")

    @field_validator("date_from", "date_to")
    @classmethod
    def _dates(cls, value: str | None) -> str | None:
        _real_date(value)
        if value is not None and not "1753" <= value[:4] <= "2099":
            raise ValueError("日期超出可查询的范围")
        return value

    @model_validator(mode="after")
    def _narrow(self) -> IaJournalIn:
        if self.date_from is not None and self.date_to is not None and self.date_from > self.date_to:
            raise ValueError("date_from 不能晚于 date_to")
        if self.inv is None and self.period_from != self.period_to:
            raise ValueError("未指定 inv 时一次只能查询一个会计期间：请指定 inv，或让 period_from 与 period_to 相同")
        return self


class IaLedgerIn(_IaIn):
    inv: Word = Field(..., description="存货编码，1 到 60 个字符")
    batch: Word | None = Field(None, description="批号等于")

    def audit_ref(self) -> str:
        return self.inv


class IaEnSummaryIn(_IaIn):
    inv: Word | None = Field(None, description="存货编码等于")
    customer: CusCode | None = Field(None, description="客户编码等于")
    bus_type: BusType | None = Field(None, description="业务类型名称等于，如普通销售、分期收款、委托代销")
    by_wh: StrictBool | None = Field(None, description="缺省 true：按仓库分行")
    by_customer: StrictBool | None = Field(None, description="缺省 true：按客户分行")
    nonzero: StrictBool | None = Field(None, description="缺省 true：不列全为 0 的行")


class _IaOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到")
    fiscal_year: Scalar = Field(None, description="会计年度")
    period_from: Scalar = Field(None, description="起始记账期间")
    period_to: Scalar = Field(None, description="截止记账期间")
    next: str | None = Field(None, description=_NEXT)


class IaJournalOut(_IaOut):
    totals: dict[str, Any] | None = Field(None, description="count（行数）、in_qty、out_qty、in_amt、out_amt")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="每行：date、period、vou_type、code（单据号）、inv_code、inv_name、wh_code、wh_name、batch、bus_type、"
        "in_qty、out_qty、in_amt、out_amt、unit_cost、pz_id（凭证业务号）、line_id（记录号）；"
        "给结存时另有 balance、balance_amt",
    )


class IaLedgerOut(_IaOut):
    inv: str | None = Field(None, description="存货编码")
    inv_name: str | None = Field(None, description="存货名称")
    inv_std: str | None = Field(None, description="规格型号")
    opening: dict[str, Any] | None = Field(None, description="期初结存：qty、amt")
    carry: dict[str, Any] | None = Field(None, description="本页第一行之前的结存：qty、amt")
    closing: dict[str, Any] | None = Field(None, description="期末结存：qty、amt；还有下一页时为 null")
    period_in_qty: float | None = Field(None, description="所选期间收入数量合计")
    period_out_qty: float | None = Field(None, description="所选期间发出数量合计")
    period_in_amt: float | None = Field(None, description="所选期间收入金额合计")
    period_out_amt: float | None = Field(None, description="所选期间发出金额合计")
    items: list[dict[str, Any]] | None = Field(
        None,
        description="每行：date、period、vou_type、code、wh_code、wh_name、batch、bus_type、in_qty、out_qty、in_amt、"
        "out_amt、unit_cost、balance、balance_amt、pz_id、line_id",
    )


class IaEnSummaryOut(_IaOut):
    sale_costing: str | None = Field(None, description="账套的销售成本核算方式（存货核算选项）")
    totals: dict[str, Any] | None = Field(
        None,
        description="count（分组行数）、opening、in_qty、out_qty、closing、opening_amt、in_amt、out_amt、closing_amt",
    )
    items: list[dict[str, Any]] | None = Field(
        None,
        description="每行：inv_code、inv_name、wh_code、wh_name、cus_code、cus_name、opening、in_qty、out_qty、closing、"
        "opening_amt、in_amt、out_amt、closing_amt",
    )
