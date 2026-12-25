"""票据处理（notes/process：托收 / 结算 9A、贴现 9D、背书冲应付 9E、退回 9C）的请求和响应。
校验规则与桥的 NotesProcReq 一致；应付票据（flag AP）只收结算、退回，只对测试账套开放。"""

from __future__ import annotations

from decimal import Decimal
from typing import Literal

from pydantic import BaseModel, Field, StrictInt, StrictStr, field_validator, model_validator

from u8co_api.co_models import _ID_MAX, CoAuth
from u8co_api.co_models_arap import ArapFlag
from u8co_api.co_models_arap_proc import (
    ProcLineIn,
    _cents,
    _check_lines,
    _total,
    has_control,
)
from u8co_api.co_models_arap_proc_out import ProcRowOut
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

_AMOUNT_MAX = 1000000000000
_SERIAL_MAX = 999999999999999
_LINES_MAX = 50
# 背书可冲的应付单据类型（与桥 NotesProcReq.ApTypes 同文）；不随并账、红票对冲的类型名单变化。
_AP_TYPES = ("01", "02", "P0")
# 各 op 专用的字段（其他 op 给了就 400，同桥的 Absent）。
_OP_FIELDS = (
    (("settle", "discount"), "结算、贴现", ("bank_code", "bank_name")),
    (("discount",), "贴现", ("expense", "interest", "rate")),
    (("endorse",), "背书", ("vendor", "ap_lines")),
)

# 应付票据只开放的 op（与桥 NotesProcReq.ApNotesOps 同文；U8 UA_Auth 实测 AP2402 无贴现、背书功能）。
_AP_OPS = ("settle", "return")
AP_OPS_REFUSED = "U8 应付票据没有贴现、背书功能，只支持结算（settle）、退回（return）"

PROC_SUMMARY = "处理票据"
PROC_HELP = (
    "应收（应付）票据的结算、贴现、背书、退回，返回处理号供取消、制单使用。"
    "应付票据只收 settle、return，默认关闭且只对测试账套开放。"
)


def _text(value: str | None, name: str) -> str | None:
    if value is not None and (not value.strip() or has_control(value)):
        raise ValueError(f"{name} 无效")
    return value


def _range_amount(start: int, end: int) -> Decimal:
    return Decimal(end - start + 1) / 100


class CoNoteProcIn(CoAuth):
    flag: ArapFlag = Field(
        ..., description="AR 应收票据、AP 应付票据（只收 settle、return，第二级写入，默认关闭，打开后只对测试账套开放），也是登录子系统"
    )
    op: Literal["settle", "discount", "endorse", "return"] = Field(
        ...,
        description="settle 托收 / 结算（9A）、discount 贴现（9D）、endorse 背书冲应付（9E）、"
        "return 退回（9C，生成应收单；应付票据生成应付单）",
    )
    note: StrictInt | StrictStr = Field(..., description="票据号（字符串，最多 120 字）或票据主键 Auto_ID（整数）")
    amount: float | None = Field(
        None,
        gt=0,
        le=_AMOUNT_MAX,
        allow_inf_nan=False,
        strict=True,
        description="处理金额（本位币），最多两位小数；省略时背书取 ap_lines 合计，其余取票据余额",
    )
    sub_start: StrictInt | None = Field(
        None, ge=1, le=_SERIAL_MAX, description="分包票据的子票区间起号，与 sub_end 成对"
    )
    sub_end: StrictInt | None = Field(None, ge=1, le=_SERIAL_MAX, description="子票区间止号，不小于 sub_start")
    bank_code: str | None = Field(
        None, min_length=1, max_length=40, description="结算银行科目（末级银行科目）：结算、贴现必填"
    )
    bank_name: str | None = Field(None, min_length=1, max_length=100, description="银行名称；省略取科目上级的名称")
    expense: float | None = Field(
        None, ge=0, le=_AMOUNT_MAX, allow_inf_nan=False, strict=True, description="贴现：贴现息、手续费，缺省 0"
    )
    interest: float | None = Field(
        None, ge=0, le=_AMOUNT_MAX, allow_inf_nan=False, strict=True, description="贴现：票据利息，缺省 0"
    )
    rate: float | None = Field(
        None, ge=0, le=100, allow_inf_nan=False, strict=True, description="贴现：贴现率（%），最多六位小数"
    )
    vendor: str | None = Field(None, min_length=1, max_length=20, description="背书：被背书的供应商编码，必填")
    ap_lines: list[ProcLineIn] | None = Field(
        None,
        min_length=1,
        max_length=_LINES_MAX,
        description="背书：要冲的应付单据 1 到 50 项（01 / 02 / P0，写法同 arap/transfer），合计等于背书金额",
    )
    digest: str | None = Field(None, max_length=120, description="摘要")
    dry_run: DryRunFlag = False

    @field_validator("note")
    @classmethod
    def _note(cls, value: int | str) -> int | str:
        if isinstance(value, int):
            if not 1 <= value <= _ID_MAX:
                raise ValueError("note 作为票据主键必须是 1 到 2147483647 的整数")
            return value
        if not value.strip() or len(value.strip()) > 120 or has_control(value):
            raise ValueError("note 无效")
        return value

    @field_validator("amount")
    @classmethod
    def _amount(cls, value: float | None) -> float | None:
        return _cents(value)

    @field_validator("expense", "interest")
    @classmethod
    def _fee(cls, value: float | None, info) -> float | None:
        if value is not None and Decimal(str(value)).as_tuple().exponent < -2:
            raise ValueError(f"{info.field_name} 必须不小于 0、不超过 1000000000000、最多两位小数")
        return value

    @field_validator("rate")
    @classmethod
    def _rate(cls, value: float | None) -> float | None:
        if value is not None and Decimal(str(value)).as_tuple().exponent < -6:
            raise ValueError("rate 必须在 0 到 100 之间、最多六位小数")
        return value

    @field_validator("bank_code", "bank_name", "vendor")
    @classmethod
    def _codes(cls, value: str | None, info) -> str | None:
        return _text(value, info.field_name)

    @field_validator("digest")
    @classmethod
    def _digest(cls, value: str | None) -> str | None:
        if value is not None and (has_control(value) or len(value.strip()) > 120):
            raise ValueError("digest 必须是不含控制字符、最多 120 字的字符串")
        return value

    @model_validator(mode="after")
    def _shape(self) -> CoNoteProcIn:
        if self.flag == "AP" and self.op not in _AP_OPS:
            raise ValueError(AP_OPS_REFUSED)
        for ops, title, names in _OP_FIELDS:
            if self.op not in ops:
                for name in names:
                    if getattr(self, name) is not None:
                        raise ValueError(f"{name} 只用于{title}")
        self._range()
        if self.op in ("settle", "discount") and self.bank_code is None:
            raise ValueError("缺少 bank_code（结算银行科目）")
        if self.op == "endorse":
            self._endorse()
        return self

    def _range(self) -> None:
        if self.sub_start is None and self.sub_end is None:
            return
        if self.sub_start is None or self.sub_end is None:
            raise ValueError("sub_start 与 sub_end 要同时给出")
        if self.sub_start > self.sub_end:
            raise ValueError("sub_start 不能大于 sub_end")
        if self.amount is not None and _range_amount(self.sub_start, self.sub_end) != Decimal(str(self.amount)):
            raise ValueError("amount 与子票区间的金额不一致（区间每个号 0.01 元）")

    def _endorse(self) -> None:
        if self.vendor is None:
            raise ValueError("缺少 vendor（供应商编码）")
        if self.ap_lines is None:
            raise ValueError("ap_lines 必须是 1 到 50 项")
        if any(line.type == "49" for line in self.ap_lines):
            raise ValueError("背书不支持冲付款单（49），请在 U8 客户端处理")
        _check_lines(self.ap_lines, "ap_lines", _AP_TYPES, "背书", fold=True)
        total = _total(self.ap_lines)
        if self.amount is not None and Decimal(str(self.amount)) != total:
            raise ValueError("ap_lines 的金额合计必须等于背书金额 amount")
        if self.sub_start is not None and _range_amount(self.sub_start, self.sub_end) != total:
            raise ValueError("ap_lines 的金额合计必须等于子票区间的金额")

    def audit_ref(self) -> str:
        return f"{self.op}:{self.note}"


class NoteRefOut(BaseModel):
    model_config = PASS
    id: Scalar = Field(None, description="票据主键 AP_Note.Auto_ID")
    code: Scalar = Field(None, description="票据号")
    partner: Scalar = Field(None, description="票据的往来单位编码")
    partner_name: Scalar = Field(None, description="往来单位名称")


class CoNoteProcOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    acc: Scalar = Field(None, description="账套号")
    flag: Scalar = Field(None, description="AR 或 AP")
    op: Scalar = Field(None, description="settle、discount、endorse 或 return")
    style: Scalar = Field(None, description="处理方式：9A 结算、9D 贴现、9E 背书、9C 退回")
    cancel_no: Scalar = Field(
        None, description="处理号（PJJAR… / PJTAR… / PJBAR… / CLAR…，应付票据 PJJAP… / CLAP…），取消、制单要用"
    )
    date: Scalar = Field(None, description="处理日期")
    note: NoteRefOut | None = Field(None, description="处理的票据")
    amount: Scalar = Field(None, description="处理金额（本位币）")
    remaining: Scalar = Field(None, description="处理后的票据余额")
    sub_start: Scalar = Field(None, description="子票区间起号；不是分包票据为 null")
    sub_end: Scalar = Field(None, description="子票区间止号")
    digest: Scalar = Field(None, description="摘要")
    bank_code: Scalar = Field(None, description="结算、贴现：银行科目")
    bank_name: Scalar = Field(None, description="结算、贴现：银行名称")
    net: Scalar = Field(None, description="贴现：净额 = 金额 + interest - expense")
    expense: Scalar = Field(None, description="贴现：贴现息、手续费")
    interest: Scalar = Field(None, description="贴现：票据利息")
    rate: Scalar = Field(None, description="贴现：贴现率（%）")
    vendor: Scalar = Field(None, description="背书：被背书的供应商")
    ap_rows: list[ProcRowOut] | None = Field(None, description="背书：冲掉的应付单据各行（amount、remaining）")
    r0_id: Scalar = Field(None, description="退回：生成的应收单主键 Ap_Vouch.Auto_ID")
    r0_code: Scalar = Field(None, description="退回：生成的应收单号（类型 ar_bill）")
    p0_id: Scalar = Field(None, description="应付票据退回：生成的应付单主键 Ap_Vouch.Auto_ID")
    p0_code: Scalar = Field(None, description="应付票据退回：生成的应付单号（类型 ap_bill）")
