"""客户字段 /v1/co/archives/customer_fields 的键表：一张声明式表驱动校验、帮助文字和字段说明。

键、列、类型写法与桥（ArcCusCol）一致：
text(n) 文本，首尾空白去掉后最长 n；text!(n) 同上且不能为空；code(n) 档案编码，首尾不能有空白、最长 n；
date yyyy-MM-dd；bit 只收 "0" / "1"；num[lo,hi] 小数（区间 [lo,hi] 或 [lo,hi)），num 不限区间；int 32 位整数；
postcode 邮政编码（text(20)，只含 0-9 a-z -）。引用档案是否存在、是否末级等只有桥查得到。
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from decimal import Decimal

from u8co_api.co_models_arc_cus import check_text, check_ymd

_INT32 = 2**31
_MIN_YEAR = 1900
_NUM = re.compile(r"-?\d+(\.\d{1,8})?")
_NUM_ANY = re.compile(r"-?\d+(\.\d+)?")
_MAX_DIGITS = 15
_INT = re.compile(r"-?\d+")
_POSTCODE = re.compile(r"[0-9a-z-]*")
_TEXT = re.compile(r"(text|code)(!?)\((\d+)\)")
_RANGE = re.compile(r"(num|int)\[(-?\d+),(-?\d*)([\])])(!?)")
# 霰弹豁免：客户字段的无参数类型名单，API 与客户端分包发布各存一份，由 customer_fields.json 核对。
_SIMPLE = ("date", "bit", "int", "num", "postcode")


def _define_kind(number: int) -> str:
    """自定义项 1-3 文本 20、4-6 文本 60、7-10 文本 120、11-12 整数、13-14 小数、15-16 日期。"""
    if number <= 3:
        return "text(20)"
    if number <= 6:
        return "text(60)"
    if number <= 10:
        return "text(120)"
    return "int" if number <= 12 else "num" if number <= 14 else "date"


# (键, 列, 类型, 引用 / 说明)。顺序即帮助文字里的键序；响应里的键序由桥的声明表决定。
_ROWS: tuple[tuple[str, str, str, str], ...] = (
    ("abbrname", "cCusAbbName", "text!(60)", "不分大小写唯一"),
    ("district", "cDCCode", "code(12)", "DistrictClass 末级"),
    ("end_date", "dEndDate", "date", "不早于 seed_date，未给 seed_date 时不早于建档日期"),
    ("sa_protocol", "cCusSAProtocol", "code(20)", "AA_Agreement 未停用，按 iLZYJ 过滤"),
    ("name", "cCusName", "text!(98)", "账套开启客户名称唯一（RptCusName=1）时不可重复"),
    ("tax_no", "cCusRegCode", "text(50)", ""),
    ("contact", "cCusPerson", "text(50)", ""),
    ("phone", "cCusPhone", "text(100)", ""),
    ("mobile", "cCusHand", "text(100)", ""),
    ("fax", "cCusFax", "text(100)", ""),
    ("bp", "cCusBP", "text(20)", ""),
    ("email", "cCusEmail", "text(100)", ""),
    ("address", "cCusAddress", "text(255)", ""),
    ("postcode", "cCusPostCode", "postcode", ""),
    ("legal_man", "cCusLPerson", "text(100)", ""),
    ("memo", "cMemo", "text(1000)", ""),
    ("bank_open", "cCusBank", "text(100)", ""),
    ("bank_acc_number", "cCusAccount", "text(50)", ""),
    ("ccusbankcode", "cCusBankCode", "code(50)", "AA_Bank"),
    ("pay_condition", "cCusPayCond", "code(20)", "PayCondition"),
    ("ccussscode", "cCusSSCode", "code(20)", "SettleStyle"),
    ("devliver_site", "cCusOAddress", "text(255)", "发货地址（键名沿用 EAI 拼写）"),
    ("deliver_mode", "cCusOType", "code(10)", "ShippingChoice"),
    ("deli_warehouse", "cCusWhCode", "code(10)", "Warehouse"),
    ("ccusexprotocol", "cCusExProtocol", "code(20)", "AA_Agreement，iLZYJ 为 2 或 3"),
    ("ccusotherprotocol", "cCusOtherProtocol", "code(20)", "AA_Agreement，iLZYJ 为 5"),
    ("ccuscmprotocol", "cCusCMProtocol", "code(20)", "AA_Agreement，iLZYJ 为 5、6、8、9"),
    ("ccusimagentprotocol", "cCusImAgentProtocol", "code(20)", "AA_Agreement，iLZYJ 为 12"),
    ("ccusexch_name", "cCusExch_name", "code!(50)", "币种名称（foreigncurrency.cexch_name），必填"),
    ("sort_code", "cCCCode", "code!(12)", "CustomerClass 末级，必填"),
    ("ccustradeccode", "cCusTradeCCode", "code(12)", "TradeClass 末级，同时写行业名称 cTrade"),
    ("head_corp_code", "cCusHeadCode", "code(20)", "已有客户；空串 = 本客户"),
    ("seed_date", "dCusDevDate", "date", "发展日期；end_date 不得早于它"),
    *((f"self_define{n}", f"cCusDefine{n}", _define_kind(n), "自定义项") for n in range(1, 17)),
    ("crelvendor", "cRelVendor", "code(20)", "Vendor；一个供应商只能关联一个客户"),
    ("cprimaryven", "cPrimaryVen", "code(20)", "主要供应商（Vendor，只查存在）"),
    ("bcusdomestic", "bCusDomestic", "bit", "国内"),
    ("bcusoverseas", "bCusOverseas", "bit", "国外"),
    ("bserviceattribute", "bServiceAttribute", "bit", ""),
    ("brequestsign", "bRequestSign", "bit", ""),
    ("discount_rate", "iCusDisRate", "num[0,100]", "折扣率 %"),
    ("fcusdiscountrate", "fCusDiscountRate", "num[0,100]", "现金折扣率 %"),
    ("fadvancepaymentratio", "fAdvancePaymentRatio", "num[0,100]", "预付款比例 %"),
    ("icustaxrate", "iCusTaxRate", "num[0,100)", "税率 %"),
    ("credit_check", "bCredit", "bit", "信用额度控制"),
    ("credit_by_head", "bCreditByHead", "bit", "按总公司控制信用"),
    ("credit_line", "iCusCreLine", "num[0,)", "信用额度，不小于 0"),
    ("credit_grade", "cCusCreGrade", "text(6)", "信用等级"),
    ("credit_days_check", "bCreditDate", "bit", "信用期限控制"),
    ("credit_days", "iCusCreDate", "int[0,)!", "信用天数，不小于 0，必填"),
    ("credit_company", "cCusCreditCompany", "code(20)", "已有客户；空串 = 本客户"),
    ("active", "bCusState", "bit", "有效"),
    ("price_grade", "iCostGrade", "int[-1,32767]!", "价格等级，-1 表示无，必填"),
    ("limit_sale", "bLimitSale", "bit", "限销"),
    ("country", "cCusCountryCode", "code(10)", "EX_Nation，只查存在"),
    ("port", "cCusPortCode", "code(10)", "EX_Port，只查存在"),
    ("en_name", "cCusEnName", "text(100)", "英文名称"),
    *((f"en_addr{n}", f"cCusEnAddr{n}", "text(255)", f"英文地址{n}") for n in range(1, 5)),
    ("commission_rate", "fCommisionRate", "num[0,100)", "佣金率 %"),
    ("insure_rate", "fInsueRate", "num[0,100)", "保险费率 %"),
    ("home_branch", "bHomeBranch", "bit", "国内分公司；0 时分公司地址、电话必须为空"),
    ("branch_addr", "cBranchAddr", "text(255)", "分公司地址"),
    ("branch_phone", "cBranchPhone", "text(100)", "分公司电话"),
    ("branch_person", "cBranchPerson", "text(50)", "分公司联系人"),
    ("licence_date", "bLicenceDate", "bit", "营业执照有效期控制"),
    ("licence_sdate", "dLicenceSDate", "date", "营业执照起始日期"),
    ("licence_edate", "dLicenceEDate", "date", "营业执照到期日期"),
    ("licence_adays", "iLicenceADays", "int[0,)", "营业执照预警天数"),
    ("licence_no", "cLicenceNo", "text(120)", "营业执照号"),
    ("licence_range", "cLicenceRange", "text(255)", "营业执照经营范围"),
    ("business_date", "bBusinessDate", "bit", "经营许可证有效期控制"),
    ("business_sdate", "dBusinessSDate", "date", "经营许可证起始日期"),
    ("business_edate", "dBusinessEDate", "date", "经营许可证到期日期"),
    ("business_adays", "iBusinessADays", "int[0,)", "经营许可证预警天数"),
    ("business_no", "cCusBusinessNo", "text(120)", "经营许可证号"),
    ("business_range", "cCusBusinessRange", "text(255)", "经营许可证经营范围"),
    ("cus_licence_no", "cCusLicenceNo", "text(20)", "客户证照号"),
    ("gsp_auth_no", "cCusGSPAuthNo", "text(120)", "GSP认证证书号"),
    ("gsp_auth_range", "cCusGSPAuthRange", "text(255)", "GSP认证范围"),
    ("gsp_sdate", "dCusGSPSDate", "date", "GSP认证起始日期"),
    ("gsp_edate", "dCusGSPEDate", "date", "GSP认证到期日期"),
    ("gsp_adays", "iCusGSPADays", "int[0,)", "GSP认证预警天数"),
)


@dataclass(frozen=True)
class FieldKey:
    key: str
    column: str
    kind: str  # text / code / date / bit / num / int / postcode
    limit: int = 0
    required: bool = False
    lo: Decimal | None = None
    hi: Decimal | None = None
    hi_open: bool = False
    ref: str = ""

    @property
    def span(self) -> str:
        """数值区间的写法：[lo,hi]、[lo,hi) 或只有下限的 [lo,)；没有区间为空。"""
        if self.lo is None:
            return ""
        top = "" if self.hi is None else str(self.hi)
        return f"[{self.lo},{top}{')' if self.hi_open or self.hi is None else ']'}"

    @property
    def spec(self) -> str:
        """类型的写法（同表里的类型列）。"""
        bang = "!" if self.required else ""
        if self.kind in ("text", "code"):
            return f"{self.kind}{bang}({self.limit})"
        return f"{self.kind}{self.span}{bang if self.span else ''}"


def _parse(row: tuple[str, str, str, str]) -> FieldKey:
    key, column, spec, ref = row
    text = _TEXT.fullmatch(spec)
    if text is not None:
        return FieldKey(key, column, text[1], int(text[3]), text[2] == "!", ref=ref)
    span = _RANGE.fullmatch(spec)
    if span is not None:
        return FieldKey(
            key,
            column,
            span[1],
            lo=Decimal(span[2]),
            hi=Decimal(span[3]) if span[3] else None,
            hi_open=span[4] == ")",
            required=span[5] == "!",
            ref=ref,
        )
    if spec not in _SIMPLE:
        raise ValueError(f"未知类型 {spec}")
    return FieldKey(key, column, spec, 20 if spec == "postcode" else 0, ref=ref)


KEYS: dict[str, FieldKey] = {row[0]: _parse(row) for row in _ROWS}
FIELD_KEYS = tuple(KEYS)


def _check_num(spec: FieldKey, value: str, label: str) -> None:
    if _NUM.fullmatch(value) is None:
        raise ValueError(f"{label} 必须是小数（可带负号，小数最多 8 位）")
    if len(value.replace("-", "").replace(".", "").lstrip("0")) > _MAX_DIGITS:
        raise ValueError(f"{label} 最多 {_MAX_DIGITS} 位有效数字")
    _check_range(spec, Decimal(value), label)


def _check_range(spec: FieldKey, number: Decimal, label: str) -> None:
    if spec.lo is None:
        return
    over = spec.hi is not None and (number > spec.hi or (spec.hi_open and number == spec.hi))
    if number < spec.lo or over:
        raise ValueError(f"{label} 必须在 {spec.span} 内")


def _check_date(value: str, label: str) -> None:
    check_ymd(value, label)
    if int(value[:4]) < _MIN_YEAR:
        raise ValueError(f"{label} 年份不能早于 {_MIN_YEAR}")


def _check_bit(value: str, label: str) -> None:
    # 霰弹豁免：客户布尔字段只收 0 / 1，API 与客户端分包发布各存一份，由 customer_fields.json 核对。
    if value not in ("0", "1"):
        raise ValueError(f"{label} 只能是 0 或 1")


def _check_text(spec: FieldKey, value: str, label: str) -> None:
    if spec.required and value.strip() == "":
        raise ValueError(f"{label} 不能为空")
    check_text(value.strip(), label, spec.limit, trimmed=False)


def _check_code(spec: FieldKey, value: str, label: str) -> None:
    if value == "" and spec.required:
        raise ValueError(f"{label} 不能为空")
    check_text(value, label, spec.limit)


def check_value(spec: FieldKey, value: str, label: str) -> None:
    """写入值：空串表示清空（必填键、bit 不能空）。"""
    kind = spec.kind
    if kind == "bit":
        _check_bit(value, label)
    elif kind == "text":
        _check_text(spec, value, label)
    elif kind == "code":
        _check_code(spec, value, label)
    elif value == "":
        if spec.required:
            raise ValueError(f"{label} 不能为空")
    elif kind == "postcode":
        _check_postcode(value.strip(), label)
    elif kind == "date":
        _check_date(value, label)
    elif kind == "int":
        _check_int(value, label)
        _check_range(spec, Decimal(value), label)
    else:
        _check_num(spec, value, label)


def _check_postcode(value: str, label: str) -> None:
    if len(value) > 20 or _POSTCODE.fullmatch(value) is None:
        raise ValueError(f"{label} 最长 20 位，只能含 0-9、小写 a-z、-")


def _check_int(value: str, label: str) -> None:
    if _INT.fullmatch(value) is None or not -_INT32 <= int(value) < _INT32:
        raise ValueError(f"{label} 必须是 32 位整数")


def check_expect_value(spec: FieldKey, value: str, label: str) -> None:
    """expect 的当前值：只核对，写法宽松（库里的旧数据可以有首尾空白），编码类与桥一致。"""
    kind = spec.kind
    if kind == "code":
        check_text(value, label, spec.limit)
    # 霰弹豁免：expect 里按长度核对的文本类型，API 与客户端分包发布各存一份，由 customer_fields.json 核对。
    elif kind in ("text", "postcode"):
        if len(value) > spec.limit:
            raise ValueError(f"{label} 最长 {spec.limit} 个字符")
    elif kind == "bit":
        _check_bit(value, label)
    elif value == "":
        return
    elif kind == "date":
        check_ymd(value, label)
    elif kind == "int":
        _check_int(value, label)
    elif _NUM_ANY.fullmatch(value) is None:
        raise ValueError(f"{label} 必须是小数")


def check_key_names(values: dict[str, str], label: str, allowed: tuple[str, ...]) -> None:
    unknown = sorted(set(values) - set(allowed))
    if unknown:
        raise ValueError(f"{label} 有不认识的键: {', '.join(unknown)}；可用 {'、'.join(allowed)}")


def check_date_order(fields: dict[str, str]) -> None:
    """同一请求里 end_date 与 seed_date 都给了值时，end_date 不得早于 seed_date。"""
    end, seed = fields.get("end_date", ""), fields.get("seed_date", "")
    if end and seed and end < seed:
        raise ValueError("fields.end_date 不能早于 fields.seed_date")
