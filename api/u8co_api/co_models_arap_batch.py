"""应收应付处理的批次操作：取消处理（arap/process/cancel）、处理制单（arap/process/voucher）、
汇兑损益与取消（arap/exchange_gain、arap/exchange_gain/cancel，只对测试账套开放）的请求。
校验规则与桥的 ArapProcCancelReq、ArapProcVoucherReq、ArapExGainReq 一致；出参见 co_models_arap_proc_out。"""

from __future__ import annotations

import re
from decimal import Decimal

from pydantic import Field, StrictBool, field_validator, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_arap import ArapFlag
from u8co_api.co_models_arap_proc import has_control
from u8co_api.co_models_arap_voucher import CashItems
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_notes_proc import AP_OPS_REFUSED

_VOUCHER_MAX = 50
_LIST_MAX = 200
_TEXT_MAX = 120

# 处理号前缀 → (处理方式, flag)。前缀由 U8 的 Ap_Proc_CancelNo 编出（cType + cFlag）。
PROC_PREFIXES = {
    "YCFAP": ("9I", "AR"),
    "FCYAR": ("9J", "AP"),
    "BZAR": ("BZ", "AR"),
    "BZAP": ("BZ", "AP"),
    "HRAR": ("9N", "AR"),
    "HPAP": ("9N", "AP"),
    "SYRAR": ("9M", "AR"),
    "SYPAP": ("9M", "AP"),
    # 票据处理：PJJAR 结算 9A、PJTAR 贴现 9D、PJBAR 背书 9E、CLAR 退回 9C。应付票据只开放结算 PJJAP、退回 CLAP
    # （只对测试账套开放，桥在登录前查），贴现、背书的 PJTAP / PJBAP 桥同样 400。
    "PJJAR": ("9A", "AR"),
    "PJTAR": ("9D", "AR"),
    "PJBAR": ("9E", "AR"),
    "CLAR": ("9C", "AR"),
    "PJJAP": ("9A", "AP"),
    "CLAP": ("9C", "AP"),
    # 坏账：发生 9G、收回 9H、计提 9F 共用 HZAR（只有应收），具体处理方式由桥按往来明细或坏账准备参数行判断。
    "HZAR": ("HZ", "AR"),
    # 核销制单（9P）：HXAR（AR）、HXAP（AP）。
    "HXAR": ("9P", "AR"),
    "HXAP": ("9P", "AP"),
}
_AP_NOTE = re.compile(r"^(PJTAP|PJBAP)[0-9]{1,20}\Z")
_STYLE_TITLES = {
    "9I": "应收冲应付",
    "9J": "应付冲应收",
    "BZ": "并账",
    "9N": "红票对冲",
    "9M": "汇兑损益",
    "9A": "票据结算",
    "9D": "票据贴现",
    "9E": "票据背书",
    "9C": "票据退回",
    "HZ": "坏账处理",
    "9P": "核销",
}
_NO = re.compile(r"^([A-Z]{4,5})[0-9]{1,20}\Z")
_CANCEL_NO = r"^(YCFAP|FCYAR|BZAR|BZAP|HRAR|HPAP|PJJAR|PJTAR|PJBAR|CLAR|PJJAP|CLAP|HZAR)[0-9]{1,20}$"
_FLAG_NOTE = "YCFAP、BZAR、HRAR、坏账的 HZAR 和票据的 PJJAR 等用 AR；FCYAR、BZAP、HPAP 和应付票据的 PJJAP、CLAP 用 AP"
_EXGAIN_NO = re.compile(r"^SY(RAR|PAP)[0-9]{1,20}\Z")

CANCEL_SUMMARY = "取消应收应付处理"
CANCEL_HELP = (
    "按处理号整批取消一次应收应付处理（转账、并账、红票对冲、票据、坏账），cancel_no "
    "前缀须与 flag 一致。已制单须先用 arap/voucher/delete 删凭证；"
    "应付票据与坏账属默认关闭的第二级写入，仅对测试账套开放。"
)
VOUCHER_SUMMARY = "生成处理凭证"
VOUCHER_HELP = (
    "把同一类处理的 1 到 50 个处理号合成一张总账凭证，对应 U8「制单处理」（含核销 9P、坏账 9F/9G/9H 等）。"
    "汇兑损益须给 pl_code；应付票据、坏账、汇兑损益属默认关闭的第二级写入，仅对测试账套开放；"
    "核销 9P（HXAR/HXAP）为第一级写入（需开启选项 bHXNeedZd）。"
)
EXGAIN_SUMMARY = "登记汇兑损益"
EXGAIN_HELP = (
    "按外币余额和调整汇率计算本币差额，登记应收（应付）汇兑损益，每个往来单位、单据一个处理号。"
    "默认关闭，仅对测试账套开放；登记日期取登录日期 date，须在未结账期间内。"
)
EXGAIN_CANCEL_SUMMARY = "取消汇兑损益"
EXGAIN_CANCEL_HELP = (
    "取消已登记、未制单的汇兑损益；省略 cancel_nos 时取消登录日期当天的全部未制单汇兑损益。"
    "默认关闭，仅对测试账套开放；已制单须先删凭证。"
)


def _printable(value: str, name: str) -> str:
    if has_control(value):
        raise ValueError(f"{name} 不能含控制字符")
    return value


class CoArapProcCancelIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    cancel_no: str = Field(
        ...,
        pattern=_CANCEL_NO,
        description=(
            "处理号，前缀后接数字：YCFAP、FCYAR、BZAR / BZAP、HRAR / HPAP、PJJAR / PJTAR / PJBAR / CLAR、"
            "PJJAP / CLAP、HZAR；含义见接口说明"
        ),
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _same_flag(self) -> CoArapProcCancelIn:
        if _prefix(self.cancel_no)[1] != self.flag:
            raise ValueError("cancel_no 与 flag 不一致（" + _FLAG_NOTE + "）")
        return self

    def audit_ref(self) -> str:
        return self.cancel_no


def _prefix(no: str) -> tuple[str, str]:
    """处理号 → (处理方式, flag)；不认识返回 ("", "")。"""
    match = _NO.match(no)
    return PROC_PREFIXES.get(match.group(1), ("", "")) if match else ("", "")


class CoArapProcVoucherIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统和凭证的制单系统")
    cancel_nos: list[str] = Field(
        ...,
        min_length=1,
        max_length=_VOUCHER_MAX,
        description="同一类处理的 1 到 50 个处理号（如 YCFAP000000000001），不能重复",
    )
    sign: str | None = Field(None, min_length=1, max_length=2, description="凭证类别；省略按处理类型选（收 / 付 / 转，账套没有时用唯一的类别，有几个时 409）")
    voucher_date: str | None = Field(
        None, pattern=r"^\d{4}-\d{2}-\d{2}$", description="制单日期；省略取各批次处理日期中最晚的"
    )
    digest: str | None = Field(None, max_length=_TEXT_MAX, description="摘要；省略取往来明细上的摘要")
    pl_code: str | None = Field(
        None,
        min_length=1,
        max_length=40,
        pattern=r"^\S+$",
        description="汇兑损益科目编码（如 660399）：只用于汇兑损益，且必填",
    )
    expense_code: str | None = Field(
        None,
        min_length=1,
        max_length=40,
        pattern=r"^\S+$",
        description="贴现费用科目编码：只用于票据贴现（PJTAR），省略取基本科目设置",
    )
    cash_items: CashItems = None
    dry_run: DryRunFlag = False

    @field_validator("digest")
    @classmethod
    def _digest(cls, value: str | None) -> str | None:
        return value if value is None else _printable(value, "digest")

    @model_validator(mode="after")
    def _one_kind(self) -> CoArapProcVoucherIn:
        styles = set()
        for no in self.cancel_nos:
            style, flag = _prefix(no)
            if _AP_NOTE.match(no):
                raise ValueError(AP_OPS_REFUSED)
            if not style:
                raise ValueError(
                    "批次号必须是 YCFAP、FCYAR、BZAR、BZAP、SYRAR、SYPAP、HRAR、HPAP、"
                    "PJJAR、PJTAR、PJBAR、CLAR、PJJAP、CLAP、HZAR、HXAR、HXAP 后接数字"
                )
            if flag != self.flag:
                raise ValueError(
                    "批次号与 flag 不一致（YCFAP、BZAR、SYRAR、HRAR、HZAR、HXAR 和票据的 PJJAR 等用 AR；"
                    "FCYAR、BZAP、SYPAP、HPAP、HXAP 和应付票据的 PJJAP、CLAP 用 AP）"
                )
            styles.add(style)
        if len(styles) > 1:
            raise ValueError("一次只能给同一类处理的批次号（" + _STYLE_TITLES[_prefix(self.cancel_nos[0])[0]] + "）")
        if len(set(self.cancel_nos)) != len(self.cancel_nos):
            raise ValueError("cancel_nos 有重复的批次号")
        self._pl_code(styles == {"9M"})
        if self.expense_code is not None and styles != {"9D"}:
            raise ValueError("expense_code 只用于票据贴现（PJTAR）制单")
        return self

    def _pl_code(self, needed: bool) -> None:
        if needed and self.pl_code is None:
            raise ValueError("汇兑损益制单必须给 pl_code（汇兑损益科目编码，如 660399）")
        if not needed and self.pl_code is not None:
            raise ValueError("pl_code 只用于汇兑损益（SYRAR / SYPAP）制单")

    def audit_ref(self) -> str:
        more = len(self.cancel_nos) - 1
        return self.cancel_nos[0] + (f"+{more}" if more else "")


def _unique(values: list[str], name: str) -> list[str]:
    if len(set(values)) != len(values):
        raise ValueError(f"{name} 里有重复的编码" if name == "partners" else f"{name} 里有重复的处理号")
    return values


class CoArapExGainIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    currency: str = Field(..., min_length=1, max_length=20, description="外币名称，如 美元")
    rate: float | None = Field(
        None,
        gt=0,
        le=1000000,
        allow_inf_nan=False,
        strict=True,
        description="调整汇率，最多 10 位小数；省略取该期外币设置里的调整汇率",
    )
    partners: list[str] | None = Field(
        None, min_length=1, max_length=_LIST_MAX, description="1 到 200 个客户（供应商）编码，不能重复；省略为全部"
    )
    settle_cleared: StrictBool | None = Field(None, description="缺省 true：原币已结清只剩本币尾差的单据一并结清")
    dry_run: DryRunFlag = False

    @field_validator("currency")
    @classmethod
    def _currency(cls, value: str) -> str:
        if not value.strip():
            raise ValueError("缺少 currency（外币名称，如 美元）")
        return _printable(value, "currency")

    @field_validator("rate")
    @classmethod
    def _scale(cls, value: float | None) -> float | None:
        if value is not None and Decimal(str(value)).as_tuple().exponent < -10:
            raise ValueError("rate 必须大于 0、不超过 1000000、最多 10 位小数")
        return value

    @field_validator("partners")
    @classmethod
    def _partners(cls, value: list[str] | None) -> list[str] | None:
        if value is None:
            return value
        for code in value:
            if not code.strip() or len(code.strip()) > 20 or has_control(code):
                raise ValueError("partners 里的编码无效")
        return _unique([code.strip() for code in value], "partners")

    def audit_ref(self) -> str:
        return self.currency


class CoArapExGainCancelIn(CoAuth):
    flag: ArapFlag = Field(..., description="应收 AR 或应付 AP，也是登录子系统")
    cancel_nos: list[str] | None = Field(
        None,
        min_length=1,
        max_length=_LIST_MAX,
        description="1 到 200 个处理号（SYRAR… / SYPAP…）；省略时取消登记日期为登录日期 date 的全部未制单汇兑损益",
    )
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _nos(self) -> CoArapExGainCancelIn:
        for no in self.cancel_nos or []:
            if _EXGAIN_NO.match(no) is None:
                raise ValueError("cancel_nos 里必须是 SYRAR 或 SYPAP 后接数字的处理号")
            if _prefix(no)[1] != self.flag:
                raise ValueError("处理号与 flag 不一致（SYRAR 是应收、SYPAP 是应付）")
        if self.cancel_nos is not None:
            _unique(self.cancel_nos, "cancel_nos")
        return self

    def audit_ref(self) -> str:
        if not self.cancel_nos:
            return "date:" + (self.date or "")
        more = len(self.cancel_nos) - 1
        return self.cancel_nos[0] + (f"+{more}" if more else "")
