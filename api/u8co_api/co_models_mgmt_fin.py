"""经营管理查询 mgmt/bs（资产负债表）、mgmt/ratios（财务比率）的请求模型和接口说明。

公共字段（logins、fiscal_year、期间、consolidate）和响应信封在 co_models_mgmt。
"""

from __future__ import annotations

from pydantic import Field, StrictBool

from u8co_api.co_models_mgmt import MgmtIn, mgmt_doc

_UNPOSTED = "为 true 时含未记账凭证（不含作废）"


class MgmtBsIn(MgmtIn):
    include_unposted: StrictBool = Field(False, description=_UNPOSTED)


class MgmtRatiosIn(MgmtIn):
    include_unposted: StrictBool = Field(False, description=_UNPOSTED + "，资产负债表和利润表一致")


BS_SUMMARY = "经营管理：资产负债表"
BS_HELP = mgmt_doc(
    "按账套出具资产负债表：opening 为 period_from 期初（period_from=1 即年初数），closing 为 period_to 期末（只读）。",
    (
        "取数：总账科目余额表，缺省只含已记账凭证",
        "按资产负债表行定义归行：缺省为新会计准则一级科目，部署时可用 U8CO_MGMT_BS_LINES_FILE 改",
        "资产类为借减贷，负债和所有者权益类为贷减借；备抵科目（坏账准备、累计折旧、减值准备、累计摊销）并在所抵减的资产行",
        "生产成本、制造费用、劳务成本归存货，研发支出归开发支出",
        "未分配利润含本年利润、利润分配和尚未结转的损益科目余额，结转前报表照样平衡",
        "lines 每行：id、name、group（current_asset、noncurrent_asset、current_liability、noncurrent_liability、equity）、"
        "opening、closing",
        "totals：current_assets、noncurrent_assets、total_assets、current_liabilities、noncurrent_liabilities、"
        "total_liabilities、total_equity、total_liabilities_equity，各有 opening、closing",
        "balanced：资产总计与负债和所有者权益总计两列都相差小于 0.01；difference 是两列的差额（资产减负债和权益）",
        "行定义之外、有余额的科目列在 unmapped（code、name、opening、closing 借减贷，line 归入的行）和 warnings，"
        "并按科目编码首位归入未归类行：1、5 其他资产（unclassified_assets，非流动），2 其他负债（unclassified_liabilities，"
        "流动），4 其他权益（unclassified_equity），3 按期末余额方向归资产或负债；未归类行只在有数时出现，在本类最后",
        "编码首位不是 1 到 5 的科目归不了类，没有计入各行，差额见 difference；可在行定义文件里明确归类",
        "ratios（取 closing）：current_ratio、quick_ratio（扣除存货）、cash_ratio、debt_to_asset、debt_to_equity；"
        "分母 ≤ 0 或取数被遮蔽时为 null",
        "被字段权限遮蔽的金额为 null：期初或期末某一列有遮蔽时该列全部行、合计、difference 和 balanced 为 null，"
        "比率随之为 null，字段名列在 masked_fields",
        "合并时各行按账套相加，再按公司间对照的往来单位从应收账款、应付账款中抵销内部往来（rule: ic_arap，"
        "期初、期末各按当时的余额），明细见 eliminations",
        "合并时不抵销长期股权投资与子公司所有者权益，也不抵销存货中未实现的内部利润（见 notes）",
    ),
)
RATIOS_SUMMARY = "经营管理：财务比率"
RATIOS_HELP = mgmt_doc(
    "按同一期间的资产负债表和利润表计算偿债、杠杆、盈利和营运比率（只读）。",
    (
        "days：period_from 到 period_to 的自然日数",
        "liquidity：current_ratio、quick_ratio、cash_ratio（取期末）",
        "leverage：debt_to_asset、debt_to_equity、equity_ratio（取期末）",
        "profitability：gross_margin_pct、net_margin_pct、roa_pct、roe_pct（百分比；roa、roe 按 365 ÷ days 年化，"
        "分母取期初与期末的平均）",
        "efficiency：inventory_days、receivable_days（应收票据加应收账款）、payable_days（应付票据加应付账款）、"
        "cash_cycle_days、asset_turnover（年化）；平均数取期初与期末的平均",
        "inputs：计算用到的原始数（revenue、cogs、gross_profit、net_profit、期末数和 avg_* 平均数）",
        "百分比两位小数，天数一位小数，倍数两位到四位小数",
        "取不到、被遮蔽或分母 ≤ 0 的比率为 null，原因码在 missing（ratio id → bs_unavailable、pnl_unavailable、"
        "masked、not_found、denominator_not_positive）",
        "资产负债表、利润表口径与 mgmt/bs、mgmt/pnl 相同，合并时用合并数",
        "整份结果按本路由自己的缓存键缓存",
    ),
)
