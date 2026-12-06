"""经营管理查询（/v1/co/mgmt/*）的公共请求模型、响应信封，以及 mgmt/meta、mgmt/pnl 的模型。

其它经营管理报表（sales、arap、cash_stock、overview）的模型在 co_models_mgmt_reports，继承这里的 MgmtIn。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field, StrictBool, StrictInt, model_validator

from u8co_api.co_doctext import op_doc
from u8co_api.co_models_ic import MAX_ACCOUNTS, IcLogin
from u8co_api.co_models_gl import PASS, Scalar
from u8co_api.errors import FieldValueError

_FORBID = ConfigDict(extra="forbid")
PnlDim = Literal["dept", "item"]
PnlDetail = Literal["prefix4", "leaf"]
CompareBasis = Literal["prior_period", "prior_year"]
MIN_YEAR = 2000

# 各经营管理报表共用的用法、规则和错误（mgmt/meta 不合并、不缓存，另写）。
MGMT_USAGE = (f"logins 给 1 到 {MAX_ACCOUNTS} 个账套的登录", "多个账套缺省合并；不要合并时写 consolidate=false")
MGMT_RULES = (
    "合并要求各账套在公司间对照（U8CO_IC_MAP_FILE）的同一组里",
    "先读各账套的月结状态和数据水位（mgmt/meta），结果按水位缓存；销售、往来不依赖总账，meta 因权限不足读不到的账套照样出报表（不缓存）",
    "所选期间各账套都已总账结账时缓存 6 小时，否则 60 秒；响应的 cache 给出 hit、age_s",
    "部分账套失败仍返回 200：失败的账套写进 warnings，complete 为 false，consolidated 为 null",
)
MGMT_ERRORS = (
    "403 account_not_allowed：令牌不能用其中某个账套",
    "404 ic_not_configured：合并时没配置对照",
    "400 ic_group_mismatch：合并时账套不在同一组",
    "403 no_permission：全部账套都功能权限不足",
    "503：全部账套失败（原因不都是权限不足）",
)


def mgmt_doc(lead: str, rules: tuple[str, ...], usage: tuple[str, ...] = ()) -> str:
    """经营管理报表的接口说明：本报表的用法、规则在前，共用的在后。"""
    return op_doc(
        lead,
        ("用法", (*usage, *MGMT_USAGE)),
        ("规则", (*rules, *MGMT_RULES)),
        ("错误", MGMT_ERRORS),
    )


COMPARE_DOC = (
    "对比期间：prior_year 上年同期；prior_period 紧邻的上一段等长期间（须整段落在本年度或上一年度）；"
    "对比年度不能早于 2000。缺省不对比"
)
COMPARE_RULES = (
    "对比期间用同一组登录读取本期成功的账套，年度改为对比年度，登录日期改为对比期间最后一个自然月的月末；"
    "不读对比期间的结账状态",
    "合并数的对比是对比期间同样合并、抵销后的数；delta = current − previous，"
    "delta_pct = delta ÷ |previous| × 100（两位小数，previous 为 0 或任一侧为 null 时 null）",
    "对比期间读不到的账套（如没有该年度）compare 为 null 并写进 warnings，本期结果照常；这样的结果不缓存",
    "对比期间在上一年度时结果最多缓存 60 秒",
)


META_SUMMARY = "经营管理：月结状态与数据水位"
META_HELP = op_doc(
    "按账套列出会计年度各期间的结账状态和数据水位，用来判断数据是否已定稿（只读）。",
    ("用法", (f"logins 给 1 到 {MAX_ACCOUNTS} 个账套的登录",)),
    (
        "规则",
        (
            "结账状态覆盖总账、销售、采购、库存、存货核算、应收、应付",
            "另给未记账凭证数、各模块是否启用",
            "数据水位：最近的凭证、单据",
            "不缓存，不合并；各账套的结果列在 by_account",
            "部分账套失败仍返回 200：失败的账套写进 warnings，complete 为 false",
        ),
    ),
    ("错误", ("403 account_not_allowed：令牌不能用其中某个账套", "403 no_permission：全部账套都功能权限不足", "503：全部账套失败")),
)
PNL_SUMMARY = "经营管理：利润表"
PNL_HELP = mgmt_doc(
    "按账套和期间汇总损益科目，出具利润表（只读）。",
    (
        "缺省只含已记账凭证；不含作废凭证和期末结转本年利润的凭证",
        "按利润表行定义取数：缺省为新会计准则一级科目，部署时可用 U8CO_MGMT_LINES_FILE 改",
        "行：营业收入、营业成本、各项费用，派生毛利、营业利润、利润总额、净利润",
        "收入类为贷减借，费用类为借减贷",
        "行定义之外的损益科目列在各账套的 unmapped（code、name、net 贷减借）",
        "lines 每行：id、name、kind（line 取数行、derived 派生行）、sign（income、expense，派生行没有）",
        "lines 每行另有 total（期间合计）、periods（期间 → 金额）；拆维度时取数行另有 by_dim",
        "ratios：gross_margin_pct、net_margin_pct（百分比）",
        "合并时各行按账套相加，再按公司间对照的 rev_cogs 抵销内部收入和成本",
        "合并时毛利率、净利率按合并数重算；期末存货中未实现的内部利润不抵销（见 notes）",
        "compare 给出对比期间：各账套和合并数另有 compare（lines、ratios 每项 current、previous、delta、delta_pct）",
        *COMPARE_RULES,
    ),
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
