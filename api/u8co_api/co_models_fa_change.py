"""固定资产变动单新增 /v1/co/fa/changes/create 的请求和响应。校验规则与桥的 FaChangeReq 一致，响应放行桥多给的字段。

经 U8 官方 EAI 组件新增变动单（U8「固定资产 → 变动单」）；变动单删除、资产减少在 U8 客户端做。
"""

from __future__ import annotations

import re
from decimal import Decimal, InvalidOperation
from typing import Any

from pydantic import BaseModel, ConfigDict, Field, StrictFloat, StrictInt, StrictStr, model_validator

from u8co_api.co_models import CoAuth
from u8co_api.co_models_dry import DryRunFlag

_OUT = ConfigDict(extra="allow")
_AMOUNT = re.compile(r"[0-9]{1,12}(\.[0-9]{1,2})?")
_CODE = re.compile(r"[0-9A-Za-z_.-]{1,20}")
_MONTHS = re.compile(r"[1-9][0-9]{0,2}")
# 现场实测通过的变动类型（与桥 FaChangeReq.Supported 一致）；其余类型桥回 409，API 不替它拒绝。
SUPPORTED_TYPES = (1, 2, 4, 5, 6, 7, 8, 9, 10, 11)
# value 的形状（与桥 FaChangeValue.Parse 一致）：编码类、使用年限、可为 0 的金额；其余支持的类型是大于 0 的金额。
_CODE_TYPES = (4, 7, 10)
_LIFE_TYPE = 6
_ZERO_OK_TYPES = (5, 9)
_METHOD_TYPE = 7
_WORK_TYPE = 8
_WORK_FIELDS = ("work_total", "work_unit", "work_done")

FA_CHANGE_SUMMARY = "新增固定资产变动单"
FA_CHANGE_HELP = (
    "为一张在用的固定资产卡片新增变动单（U8「固定资产 → 变动单」），在卡片上生成新版本。"
    "change_type 支持 1、2、4 到 11，value 随类型取值；没有撤销，请在 "
    "U8 客户端删除变动单。"
)


def _plain(value: Any) -> Decimal | None:
    if isinstance(value, bool) or not isinstance(value, (int, float, str)):
        return None
    try:
        number = Decimal(str(value).strip())
    except InvalidOperation:
        return None
    return number if number.is_finite() else None


def value_problem(kind: int, text: str) -> str:
    """支持的变动类型的 value 不合规时返回原因，合规返回空串。"""
    if kind in _CODE_TYPES:
        return "" if _CODE.fullmatch(text) else "value 必须是编码：1 到 20 个数字、字母、下划线、点或连字符"
    if kind == _LIFE_TYPE:
        return "" if _MONTHS.fullmatch(text) else "value 必须是 1 到 999 的整数（变动后的使用年限，月）"
    zero_ok = kind in _ZERO_OK_TYPES
    if _AMOUNT.fullmatch(text) and (zero_ok or Decimal(text) > 0):
        return ""
    if kind == _WORK_TYPE:
        return "value 必须是大于 0 的数（变动后的工作总量），整数最多 12 位、最多 2 位小数"
    return f"value 必须是{'不小于 0' if zero_ok else '大于 0'} 的金额，最多 2 位小数"


def work_problem(name: str, value: Any) -> str:
    """work_total（大于 0）、work_done（不小于 0）不合规时返回原因（同桥 FaChangeWork.Quantity），合规返回空串。"""
    zero_ok = name == "work_done"
    number = _plain(value)
    text = str(value).strip() if isinstance(value, str) else (None if number is None else format(number, "f"))
    if text is not None and _AMOUNT.fullmatch(text) and (zero_ok or Decimal(text) > 0):
        return ""
    return f"{name} 必须是{'不小于 0' if zero_ok else '大于 0'} 的数，整数最多 12 位、最多 2 位小数"


class CoFaChangeIn(CoAuth):
    card: StrictStr | None = Field(None, min_length=1, max_length=20, description="卡片编号；与 asset_no 二选一")
    asset_no: StrictStr | None = Field(None, min_length=1, max_length=37, description="资产编号；与 card 二选一")
    change_type: StrictInt = Field(
        ...,
        ge=1,
        le=13,
        description="变动类型：1 原值增加、2 原值减少、4 使用状况调整、5 累计折旧调整、6 使用年限调整、7 折旧方法调整、"
        "8 工作总量调整、9 净残值调整、10 类别调整、11 计提减值准备；3、12、13 回 409",
    )
    value: StrictStr | None = Field(
        None,
        min_length=1,
        max_length=50,
        description="变动内容：1、2、11 变动金额（大于 0）；4、7、10 变动后的编码；5 变动后的累计折旧；"
        "6 变动后的使用年限（月，1 到 999）；8 变动后的工作总量（大于 0）；9 变动后的净残值金额。金额最多 2 位小数",
    )
    work_total: StrictInt | StrictFloat | StrictStr | None = Field(
        None, description="工作总量（大于 0）：只在 7 改为按工作量计提的折旧方法时给，且必须给"
    )
    work_unit: StrictStr | None = Field(
        None, min_length=1, max_length=10, description="工作量单位（如 小时）：只在 7 改为按工作量计提的折旧方法时给，且必须给"
    )
    work_done: StrictInt | StrictFloat | StrictStr | None = Field(
        None, description="累计工作量（不小于 0，缺省 0）：只在 7 改为按工作量计提的折旧方法时给"
    )
    reason: StrictStr = Field(..., min_length=1, max_length=200, description="变动原因")
    site_after: StrictStr | None = Field(None, min_length=1, max_length=50, description="变动后存放地点")
    handler: StrictStr | None = Field(None, min_length=1, max_length=20, description="经手人，缺省登录操作员")
    currency: StrictStr | None = Field(None, min_length=1, max_length=8, description="币种名称，缺省本位币")
    exchange_rate: StrictInt | StrictFloat | StrictStr | None = Field(None, description="汇率，缺省 1；给了就要给 currency")
    dry_run: DryRunFlag = False

    @model_validator(mode="after")
    def _shape(self) -> CoFaChangeIn:
        if (self.card is None) == (self.asset_no is None):
            raise ValueError("card（卡片编号）与 asset_no（资产编号）必须给且只能给一个")
        self._check_text()
        self._check_rate()
        if self.change_type in SUPPORTED_TYPES:
            self._check_value()
            self._check_work()
        return self

    def _check_text(self) -> None:
        for name in ("card", "asset_no", "reason", "site_after", "handler", "currency", "work_unit"):
            text = getattr(self, name)
            if text is not None and (not text.strip() or any(ord(ch) < 32 or ord(ch) == 127 for ch in text)):
                raise ValueError(f"{name} 不能为空白或含控制字符")

    def _check_rate(self) -> None:
        if self.exchange_rate is None:
            return
        rate = _plain(self.exchange_rate)
        if rate is None or rate <= 0 or rate > 1000000:
            raise ValueError("exchange_rate 必须大于 0")
        if self.currency is None:
            raise ValueError("给了 exchange_rate 就要给 currency")

    def _check_value(self) -> None:
        if self.value is None:
            raise ValueError("缺少 value（变动内容）")
        problem = value_problem(self.change_type, self.value.strip())
        if problem:
            raise ValueError(problem)

    def _check_work(self) -> None:
        """work_* 只有 7 收（形状）；目标方法要不要工作量信息由桥查（400 / 409）。"""
        given = [name for name in _WORK_FIELDS if getattr(self, name) is not None]
        if given and self.change_type != _METHOD_TYPE:
            raise ValueError(f"{given[0]} 只用于折旧方法调整（7）改为按工作量计提的方法")
        for name in ("work_total", "work_done"):
            value = getattr(self, name)
            problem = "" if value is None else work_problem(name, value)
            if problem:
                raise ValueError(problem)

    def audit_ref(self) -> str:
        return f"{self.card or self.asset_no}:{self.change_type}"


class CoFaChangeOut(BaseModel):
    model_config = _OUT
    ok: bool = Field(description="是否已新增")
    card: str | None = Field(None, description="卡片编号")
    asset_no: str | None = Field(None, description="资产编号")
    change_no: str | None = Field(None, description="新变动单号（fa_Vouchers.sNum）")
    change_type: int | None = Field(None, description="变动类型")
    period: int | None = Field(None, description="变动期间（固定资产当前期间）")
    version: int | None = Field(None, description="卡片新版本号（fa_Cards.lOptID）")
