"""经营管理查询（/v1/co/mgmt/*）的公共请求模型、响应信封，以及 mgmt/meta、mgmt/pnl 的模型。

其它经营管理报表（sales、arap、cash_stock、overview）的模型在 co_models_mgmt_reports，继承这里的 MgmtIn。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, StrictBool, StrictInt, model_validator

from u8co_api.co_models_ic import MAX_ACCOUNTS, IcLogin
from u8co_api.co_models_gl import PASS, Scalar
from u8co_api.errors import FieldValueError

_FORBID = ConfigDict(extra="forbid")
PnlDim = Literal["dept", "item"]
PnlDetail = Literal["prefix4", "leaf"]
CompareBasis = Literal["prior_period", "prior_year"]
MIN_YEAR = 2000

COMPARE_DOC = (
    "对比期间：prior_year 上年同期；prior_period 紧邻的上一段等长期间（须整段落在本年度或上一年度）"
    "；对比年度不能早于 2000。缺省不对比"
)
META_SUMMARY = "查询经营月结状态"
META_HELP = (
    "按账套列出会计年度各期间的结账状态和数据水位，用来判断数据是否已定稿（只读）。logins "
    f"给 1 到 {MAX_ACCOUNTS} 个账套；部分账套失败仍返回 200，失败的账套写进 warnings。"
)
PNL_SUMMARY = "查询经营利润表"
PNL_HELP = (
    "按账套和期间汇总损益科目，出具利润表（只读），compare 可附对比期间。多个账套缺省合并并抵销公司间内部交易，"
    "consolidate=false 不合并。"
)


META_REQUIRED = "required"
META_OPTIONAL = "optional"
META_SKIP = "skip"


def _distinct(logins: list[IcLogin]) -> None:
    accs = [login.acc for login in logins]
    if len(set(accs)) != len(accs):
        raise ValueError("logins 里的账套不能重复")


class MgmtYearIn(BaseModel):
    """经营管理请求的公共部分：登录和会计年度。"""

    model_config = _FORBID
    logins: list[IcLogin] = Field(
        ..., min_length=1, max_length=MAX_ACCOUNTS, description=f"1 到 {MAX_ACCOUNTS} 个账套的登录，账套不能重复"
    )
    fiscal_year: StrictInt = Field(..., ge=MIN_YEAR, le=2099, description="会计年度，2000 到 2099")

    @model_validator(mode="after")
    def _logins(self) -> MgmtYearIn:
        _distinct(self.logins)
        return self

    def wants_consolidation(self) -> bool:
        return False

    def period_range(self) -> tuple[int, int] | None:
        """缓存时效看的期间（含两端）；None 表示不按期间判断，一律短时缓存。"""
        return None

    def audit_ref(self) -> str:
        return str(self.fiscal_year)

    def meta_mode(self) -> str:
        """这张报表要不要读各账套的 mgmt/meta（总账数据水位、结账状态）：required 读不到的账套不往下算（缺省，总账口径）；
        optional 因功能权限不足（no_permission）读不到的账套照样出报表；skip 不读。见 co_mgmt_core.begin_mgmt。"""
        return META_REQUIRED

    def cache_params(self) -> dict[str, Any]:
        """进缓存键的参数：除登录以外的全部字段（登录另按账套和操作员进键）。"""
        return self.model_dump(mode="json", exclude={"logins"})


class MgmtIn(MgmtYearIn):
    """按期间查询的经营管理请求：一个会计年度内的期间区间，最多 12 个期间。"""

    period_from: StrictInt = Field(..., ge=1, le=12, description="起始期间，1 到 12")
    period_to: StrictInt = Field(..., ge=1, le=12, description="截止期间，1 到 12，不小于 period_from")
    consolidate: StrictBool | None = Field(
        None, description="是否合并。缺省在 2 个以上账套时为 true；只有 1 个账套时不合并"
    )

    @model_validator(mode="after")
    def _periods(self) -> MgmtIn:
        if self.period_from > self.period_to:
            raise ValueError("period_from 不能大于 period_to")
        return self

    def wants_consolidation(self) -> bool:
        if len(self.logins) < 2:
            return False
        return self.consolidate is not False

    def period_range(self) -> tuple[int, int] | None:
        return self.period_from, self.period_to

    def audit_ref(self) -> str:
        return f"{self.fiscal_year}-{self.period_from}-{self.period_to}"


class MgmtMetaIn(MgmtYearIn):
    pass


class MgmtCompareIn(MgmtIn):
    """可带对比期间的经营管理请求（mgmt/pnl、mgmt/sales）。"""

    compare: CompareBasis | None = Field(None, description=COMPARE_DOC)

    @model_validator(mode="after")
    def _compare(self) -> MgmtCompareIn:
        self.compare_window()
        return self

    def compare_window(self) -> tuple[int, int, int] | None:
        """对比期间（会计年度, 起始期间, 截止期间）；不对比时为 None。
        上一段期间跨年度、或对比年度早于 2000 时 400（field 为 compare）。"""
        if self.compare is None:
            return None
        window = self._prior_window()
        if window[0] < MIN_YEAR:
            raise FieldValueError("compare", f"对比期间在 {window[0]} 年，早于 {MIN_YEAR} 年")
        return window

    def _prior_window(self) -> tuple[int, int, int]:
        if self.compare == "prior_year":
            return self.fiscal_year - 1, self.period_from, self.period_to
        span = self.period_to - self.period_from + 1
        if self.period_from > span:
            return self.fiscal_year, self.period_from - span, self.period_from - 1
        if self.period_from == 1:
            return self.fiscal_year - 1, 13 - span, 12
        raise FieldValueError(
            "compare", f"prior_period 的对比期间跨年度：period_from 须为 1 或大于期间数 {span}，或改用 prior_year"
        )


class MgmtPnlIn(MgmtCompareIn):
    include_unposted: StrictBool = Field(False, description="为 true 时含未记账凭证（不含作废）")
    dims: list[PnlDim] = Field(
        default_factory=list,
        max_length=1,
        description="另按一个维度拆分各行：dept 部门、item 项目。缺省不拆",
    )


class MgmtOut(BaseModel):
    """经营管理查询的响应信封。"""

    model_config = PASS
    ok: bool = Field(description="至少一个账套读到")
    report: Scalar = Field(None, description="报表：meta、pnl、sales、arap、cash_stock、overview、ops、bs、ratios")
    fiscal_year: Scalar = Field(None, description="会计年度")
    period_from: Scalar = Field(None, description="起始期间")
    period_to: Scalar = Field(None, description="截止期间")
    complete: Scalar = Field(None, description="全部账套都读到时为 true")
    accounts: list[dict[str, Any]] | None = Field(
        None,
        description="每个账套：acc、name（公司间对照里的名称，没有时为账套号）、close（所选期间的结账状态，"
        "字段同 mgmt/meta 的 periods；该账套读取失败时为 null）",
    )
    by_account: dict[str, dict[str, Any]] | None = Field(
        None, description="账套号 → 成功时 {ok:true, ...该报表的数据}，失败时 {ok:false, status, error}"
    )
    consolidated: dict[str, Any] | None = Field(
        None, description="合并数（字段同 by_account 里的数据）；不合并或有账套失败时为 null"
    )
    eliminations: list[dict[str, Any]] | None = Field(None, description="合并时做的抵销")
    warnings: list[str] | None = Field(None, description="提醒，如失败的账套、没有对照的科目")
    notes: list[str] | None = Field(None, description="口径说明，如没有抵销的未实现内部利润")
    cache: dict[str, Any] | None = Field(None, description="hit（是否命中缓存）、age_s（缓存结果的秒数）")
