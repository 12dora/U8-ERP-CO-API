"""固定资产变动单新增 /v1/co/fa/changes/create 的请求和响应。校验规则与桥的 FaChangeReq 一致，响应放行桥多给的字段。

经 U8 官方 EAI 组件新增变动单（U8「固定资产 → 变动单」）；变动单删除、资产减少在 U8 客户端做。
"""

from __future__ import annotations

import re
from decimal import Decimal, InvalidOperation
from typing import Any

from pydantic import BaseModel, ConfigDict, Field, StrictFloat, StrictInt, StrictStr, model_validator

from u8co_api.co_doctext import op_doc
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
FA_CHANGE_HELP = op_doc(
    "为一张在用的固定资产卡片新增变动单（U8「固定资产 → 变动单」）：U8 在卡片上生成新版本，记录变动前后的值。",
    (
        "用法",
        (
            "card（卡片编号）与 asset_no（资产编号）二选一，按卡片当前版本变动",
            "change_type 1 到 13 是 U8 的变动类型；办理 1 原值增加、2 原值减少、4 使用状况调整、5 累计折旧调整、6 使用年限调整、"
            "7 折旧方法调整、8 工作总量调整、9 净残值调整、10 类别调整、11 计提减值准备；3、12、13 一律 409 state_mismatch"
            "「该变动类型暂不支持经接口办理，请在 U8 客户端操作」，14 以上 400",
            "value（变动内容，文本）按变动类型取值：",
            "1、2、11：变动金额，大于 0，最多 2 位小数；11 的金额记在减值准备上，不改原值",
            "4：变动后的使用状况编码（末级）；7：变动后的折旧方法编码；10：变动后的资产类别编码（末级）。"
            "编码最多 20 个字符，只含数字、字母、下划线、点和连字符",
            "5：变动后的累计折旧，不小于 0、最多 2 位小数；与现值是否相同、是否超过上限由 U8 判断",
            "6：变动后的使用年限（月），1 到 999 的整数",
            "8：变动后的工作总量，大于 0，整数最多 12 位、最多 2 位小数；工作量单位和累计工作量沿用卡片现值",
            "9：变动后的净残值金额（不是净残值率），不小于 0、最多 2 位小数；换算出的净残值率不变时 U8 拒绝",
            "7 改为按工作量计提的折旧方法（如工作量法）时必须给 work_total（工作总量，大于 0）、work_unit（工作量单位，"
            "最多 10 个字符），work_done（累计工作量，不小于 0）缺省 0；改为其他方法时不能给；其余类型都不收这三项",
            "reason（变动原因）必填，最多 200 个字符",
            "site_after（变动后存放地点）、handler（经手人，缺省登录操作员）、currency / exchange_rate（缺省本位币、汇率 1）可选",
            "使用部门和资金来源比例沿用卡片当前版本",
            "变动日期和期间取固定资产当前期间：请求的 date 在期间内用 date，落在期间之外取期间的第一天或最后一天",
            "dry_run：核对卡片、期间和变动内容后停在 U8 组件之前（validate），不写库",
        ),
    ),
    (
        "规则",
        (
            "同一张卡片同一期间可以连续做多张变动单（含同类型）；原值减少可冲回原值增加",
            "4、6、7、10 的 value 与卡片现值相同时 409 state_mismatch「变动后内容与变动前相同」",
            "5、9 的相同值和金额上限由 U8 判断（409 u8_rejected），预演不返回 U8 的结论",
            "7：卡片当前的折旧方法按工作量计提时 409 state_mismatch（改出工作量法请在客户端处理）；"
            "不计提折旧资产等由 U8 判断（409 u8_rejected）",
            "8：卡片当前的折旧方法不按工作量计提 409 state_mismatch；与卡片现有工作总量相同 409 state_mismatch",
            "每张变动单成功后固定资产的可写日期前移到变动日期；之后的变动日期不能早于它，且要在当前期间内（否则 U8 拒绝）",
            "U8 自己的检查在组件里执行，拒绝时带回 U8 原文（409 u8_rejected）",
            "组件自行提交；调用后回读新变动单和卡片新版本，响应 version 是新版本号 lOptID",
            "没有撤销：U8 的 EAI 不提供变动单删除，请在 U8 客户端（变动单删除 FA1606）处理；"
            "计提减值准备（11）没有对应的转回（12 暂不支持），要撤销也在客户端删除这张变动单",
            "写入分类 (fa_card, fa_change)：放行卡片新增、撤销（archives/create、delete 的 fa_card）不连带放行本路由；"
            "只读账套 403 account_read_only",
        ),
    ),
    (
        "限制",
        (
            "只收本位币或账套已有的币种；一次一张变动单，一张变动单一个变动类型",
            "固定资产当前期间已结账、卡片已减少、卡片是本期新增的（直接修改卡片）都不能做",
            "3 部门转移、12 转回减值准备在客户端办理：实测部门转移被 U8 组件回 "
            "「BOF 或 EOF 中有一个是“真”…」，转回减值准备回「未设置对象变量或 With block 变量」",
            "13 减值准备期初实测被 U8 记成计提减值准备（不是期初），14 增值税调整在 U8 EAI 模板的类型范围（1 到 13）之外，都在客户端办理",
            "折旧方法从工作量法改为其他方法没有实测，在客户端办理",
        ),
    ),
    (
        "权限",
        (
            "功能权限：变动单增加 FA1602（与卡片新增 FA1502 独立）",
            "数据权限：卡片全部版本的全部使用部门都在授权内（403）",
        ),
    ),
    (
        "错误",
        (
            "400 bad_request：value 的格式不符合变动类型；使用状况、折旧方法、资产类别不存在或不是末级；"
            "改为工作量法缺 work_total 或 work_unit；不该给 work_* 时给了",
            "404 not_found：卡片不存在",
            "409 period_closed：固定资产当前期间已结账",
            "409 state_mismatch：变动类型暂不支持；变动后内容与变动前相同；卡片当前按工作量计提时调整折旧方法；"
            "卡片不按工作量计提时调整工作总量；卡片已减少；"
            "卡片是固定资产当前期间新增的（请直接修改卡片）；"
            "卡片的资产编号为空或同时被其他卡片使用（U8 只按资产编号定位变动单，请在 U8 客户端处理）；读不到固定资产当前期间",
            "409 u8_rejected：U8 拒绝了变动单（原文带回）",
            "504 outcome_unknown：U8 已处理但回读不到新变动单，先用 reports/fa_changes 核对，不要直接重发",
        ),
    ),
    ("相关", ("变动单查询：reports/fa_changes", "卡片当前状态：archives/get 的 fa_card")),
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
