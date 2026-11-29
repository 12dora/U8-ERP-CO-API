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
_AMOUNT = re.compile(r"^[0-9]{1,12}(\.[0-9]{1,2})?\Z")
# 现场实测通过的变动类型（与桥 FaChangeReq.Supported 一致）；其余类型桥回 409，API 不替它拒绝。
SUPPORTED_TYPES = (1, 2, 11)

FA_CHANGE_SUMMARY = "新增固定资产变动单"
FA_CHANGE_HELP = op_doc(
    "为一张在用的固定资产卡片新增变动单（U8「固定资产 → 变动单」）：U8 在卡片上生成新版本，记录变动前后的值。",
    (
        "用法",
        (
            "card（卡片编号）与 asset_no（资产编号）二选一，按卡片当前版本变动",
            "change_type 1 到 13 是 U8 的变动类型；目前只办理 1 原值增加、2 原值减少、11 计提减值准备（现场实测通过），"
            "其余类型一律 409 state_mismatch「该变动类型暂不支持经接口办理，请在 U8 客户端操作」",
            "value（变动金额，文本）：大于 0，最多 2 位小数；11 的金额记在减值准备上，不改原值",
            "reason（变动原因）必填，最多 200 个字符",
            "site_after（变动后存放地点）、handler（经手人，缺省登录操作员）、currency / exchange_rate（缺省本位币、汇率 1）可选",
            "使用部门和资金来源比例沿用卡片当前版本",
            "变动日期和期间取固定资产当前期间：请求的 date 在期间内用 date，落在期间之外取期间的第一天或最后一天",
            "dry_run：核对卡片、期间后停在 U8 组件之前（validate），不写库",
        ),
    ),
    (
        "规则",
        (
            "同一张卡片同一期间可以连续做多张变动单（含同类型）；原值减少可冲回原值增加",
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
            "其他变动类型（部门转移、使用状况、折旧方法等）在客户端办理：实测部门转移被 U8 回 "
            "「BOF 或 EOF 中有一个是“真”…」，转回减值准备回「未设置对象变量或 With block 变量」",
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
            "404 not_found：卡片不存在",
            "409 period_closed：固定资产当前期间已结账",
            "409 state_mismatch：变动类型暂不支持；卡片已减少；卡片是固定资产当前期间新增的（请直接修改卡片）；"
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


class CoFaChangeIn(CoAuth):
    card: StrictStr | None = Field(None, min_length=1, max_length=20, description="卡片编号；与 asset_no 二选一")
    asset_no: StrictStr | None = Field(None, min_length=1, max_length=37, description="资产编号；与 card 二选一")
    change_type: StrictInt = Field(
        ..., ge=1, le=13, description="变动类型 1 到 13；目前只办理 1 原值增加、2 原值减少、11 计提减值准备，其余 409"
    )
    value: StrictStr | None = Field(None, min_length=1, max_length=50, description="变动金额：大于 0，最多 2 位小数")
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
        return self

    def _check_text(self) -> None:
        for name in ("card", "asset_no", "reason", "site_after", "handler", "currency"):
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
            raise ValueError("缺少 value（变动金额）")
        text = self.value.strip()
        if _AMOUNT.fullmatch(text) is None or Decimal(text) <= 0:
            raise ValueError("value 必须是大于 0 的金额，最多 2 位小数")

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
