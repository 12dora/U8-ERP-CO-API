"""提示模板（prompts/list、prompts/get）：经营分析、财务分析、运营分析。

每个模板生成一条用户消息，告诉模型按什么顺序调哪些工具、结论写什么。消息只引用当前会话列出的工具：
有 u8_mgmt_* 工具时用它们；没有时退回 u8_read 的报表路由；两者都没有时只说明缺少分析工具。
"""

from __future__ import annotations

import re
from collections.abc import Collection

from u8co_mcp.config import MAX_ACCOUNTS


_ACCS = re.compile(r"[\s,]+")
_ACC = re.compile(r"^[0-9]{3}\Z")
_ARGUMENTS = [
    {"name": "fiscal_year", "description": "会计年度，如 2026", "required": True},
    {"name": "period_to", "description": "截止会计期间 1 到 12", "required": True},
    {"name": "period_from", "description": "起始会计期间 1 到 12，缺省 1（年初累计）", "required": False},
    {"name": "accounts", "description": "账套号，逗号分隔，如 801,802；缺省为工具的缺省账套", "required": False},
]
_TITLES = {
    "business_analysis": ("经营分析", "收入、毛利、客户和产品结构、同比环比、应收风险"),
    "financial_analysis": ("财务分析", "资产负债结构、偿债、盈利、营运比率和利润变化"),
    "operations_analysis": ("运营分析", "库存呆滞、生产完工、质检合格率、交付准时率、订单积压"),
}
_CMP = "compare=prior_year"
_CMP_BOTH = "compare=prior_year，另取一次 compare=prior_period"

# 各模板的步骤：(工具, 说明)；{cmp} 换成对比参数
_STEPS = {
    "business_analysis": [
        ("u8_mgmt_overview", "u8_mgmt_overview：收入、毛利率、净利润、应收、存货等关键指标。"),
        ("u8_mgmt_pnl", "u8_mgmt_pnl（{cmp}）：收入、成本、费用、利润较上期的变化。"),
        (
            "u8_mgmt_sales",
            'u8_mgmt_sales（group_by=["customer"]，{cmp}）：客户结构和集中度 concentration；'
            '再用 group_by=["inventory"] 看产品结构，group_by=["period"] 看逐期趋势。',
        ),
        ("u8_mgmt_arap", 'u8_mgmt_arap（side="ar"）：逾期应收和账龄。'),
    ],
    "financial_analysis": [
        ("u8_mgmt_bs", "u8_mgmt_bs：期初、期末资产负债结构；先看 balanced 是否平衡、unmapped 有无未归类科目。"),
        ("u8_mgmt_ratios", "u8_mgmt_ratios：偿债、杠杆、盈利、营运比率；missing 列出算不出的比率及原因。"),
        ("u8_mgmt_pnl", "u8_mgmt_pnl（{cmp}）：利润构成及较上期的变化。"),
        ("u8_mgmt_arap", 'u8_mgmt_arap（side="ar" 和 "ap" 各一次）：应收应付的账龄和逾期。'),
        ("u8_mgmt_cash_stock", "u8_mgmt_cash_stock：货币资金和存货。"),
    ],
    "operations_analysis": [
        (
            "u8_mgmt_ops",
            "u8_mgmt_ops：库存呆滞（idle_pct、前 10 呆滞存货）、生产完工率、质检合格率、采购到货和销售发货准时率、"
            "未交订单积压；可用 sections 只看一部分，idle_days 缺省 180。",
        ),
        ("u8_mgmt_cash_stock", "u8_mgmt_cash_stock：存货金额和数量、本期产量、按供应商的采购额，印证库存和采购。"),
    ],
}
# 没有 u8_mgmt_* 工具时的退路：u8_read 的报表路由
_FALLBACK = {
    "business_analysis": [
        ("reports/customer_churn", "客户流失和新增"),
        ("reports/sales_price_history", "销售价格变化"),
        ("reports/open_orders", "未交订单"),
    ],
    "financial_analysis": [
        ("reports/gl_balance", "科目余额，看资产、负债、权益结构"),
        ("reports/arap_aging", "应收应付账龄"),
        ("reports/cash_flow", "现金流量"),
    ],
    "operations_analysis": [
        ("reports/stock_age", "库存库龄"),
        ("reports/production_daily", "产量"),
        ("reports/mo_progress", "生产订单进度"),
        ("reports/qm_pass_rate", "质检合格率"),
        ("reports/arrival_otif", "采购到货准时率"),
        ("reports/sales_otif", "销售发货准时率"),
    ],
}
_CONCLUSION = {
    "business_analysis": (
        "结论分三部分：结构（收入和毛利主要来自哪些客户、产品）；趋势（同比、环比的方向和幅度，指出主要驱动项）；"
        "风险（客户集中、毛利率下滑、逾期应收增加、收入下降）。最后给不超过 3 条建议。"
    ),
    "financial_analysis": (
        "结论分四部分：偿债能力（流动比率、速动比率、资产负债率）；盈利能力（毛利率、净利率、净资产收益率）；"
        "营运效率（存货、应收、应付周转天数和现金周期）；资产负债结构及期初到期末的变化。"
        "指出风险（短期偿债压力、负债偏高、周转变慢、利润下滑），最后给不超过 3 条建议。"
        "多账套合并时转述 notes 里的未抵销事项。"
    ),
    "operations_analysis": (
        "结论分四部分：库存（呆滞占比和金额）；生产与质量（完工率、合格率）；交付（采购到货、销售发货的准时率）；"
        "订单积压。指出风险（呆滞上升、完工率低、准时率低、积压集中在少数客户），最后给不超过 3 条建议。"
        "百分比的分母为 0 时是 null，按无数据说明。"
    ),
}
_CAVEAT = "只用工具返回的数据；某项取数失败（warnings）或被屏蔽（masked_fields）时说明缺口，不要推测。"
_NO_TOOLS = "当前会话没有可用的分析工具（需要经营管理工具或通用读取工具）。请联系管理员开通权限后再试。"


class PromptError(ValueError):
    """提示名或参数不对；协议层按 -32602 回。"""


def list_prompts() -> list[dict]:
    return [
        {"name": name, "title": title, "description": desc, "arguments": [dict(a) for a in _ARGUMENTS]}
        for name, (title, desc) in _TITLES.items()
    ]


def get_prompt(name: str, arguments: dict | None, tools: Collection[str], routes: Collection[str]) -> dict:
    """tools：当前会话列出的工具名；routes：u8_read 可调的读路由。"""
    if name not in _TITLES:
        raise PromptError(f"没有提示 {name}")
    year, start, end, accounts = _parse(arguments or {})
    scope = f"fiscal_year={year}, period_from={start}, period_to={end}"
    if accounts:
        scope += ", accounts=[" + ", ".join(f'"{acc}"' for acc in accounts) + "]"
    text = _text(name, scope, (year, start, end), tools, routes)
    title = _TITLES[name][0]
    return {
        "description": f"{title}：{year} 年 {start}–{end} 期间",
        "messages": [{"role": "user", "content": {"type": "text", "text": text}}],
    }


def _text(name: str, scope: str, window: tuple[int, int, int], tools: Collection[str], routes: Collection[str]) -> str:
    year, start, end = window
    head = f"请对 {year} 年 {start}–{end} 期间做{_TITLES[name][0]}。"
    steps = [text for tool, text in _STEPS[name] if tool in tools]
    if steps:
        cmp_text = _CMP_BOTH if _prior_period_ok(start, end) else _CMP
        lines = [head + f"每次调用都带：{scope}。依次调用："]
        lines += [f"{i}. " + step.replace("{cmp}", cmp_text) for i, step in enumerate(steps, 1)]
        return "\n".join(lines + [_CONCLUSION[name], _CAVEAT])
    if "u8_read" in tools:
        return _fallback_text(name, head, window, tools, routes)
    return head + _NO_TOOLS


def _fallback_text(
    name: str, head: str, window: tuple[int, int, int], tools: Collection[str], routes: Collection[str]
) -> str:
    year, start, end = window
    items = [(route, what) for route, what in _FALLBACK[name] if route in routes]
    if not items:
        return head + _NO_TOOLS
    intro = f"没有经营管理工具，改用 u8_read 逐个账套查询，期间取 {year} 年 {start}–{end} 月的起止日期。依次调用："
    lines = [head + intro]
    lines += [f"{i}. u8_read route={route}：{what}。" for i, (route, what) in enumerate(items, 1)]
    if "u8_describe" in tools:
        lines.append("请求体参数用 u8_describe route=<路由> 查。")
    return "\n".join(lines + [_CONCLUSION[name], _CAVEAT])


def _prior_period_ok(start: int, end: int) -> bool:
    """紧邻的前一个等长期间整段落在本年度或上年度内（mgmt/pnl、mgmt/sales 才接受 prior_period）。"""
    return start - (end - start + 1) >= 1 or start == 1


def _parse(arguments: dict) -> tuple[int, int, int, list[str]]:
    year = _int(arguments, "fiscal_year", 2000, 2099, None)
    end = _int(arguments, "period_to", 1, 12, None)
    start = _int(arguments, "period_from", 1, 12, 1)
    if start > end:
        raise PromptError("period_from 不能大于 period_to")
    return year, start, end, _accounts(arguments.get("accounts"))


def _int(arguments: dict, key: str, low: int, high: int, default: int | None) -> int:
    value = arguments.get(key)
    if value is None or value == "":
        if default is None:
            raise PromptError(f"缺少参数 {key}")
        return default
    if isinstance(value, bool) or not isinstance(value, (str, int)):
        raise PromptError(f"{key} 必须是 {low} 到 {high} 的整数")
    try:
        number = int(value)
    except ValueError:
        raise PromptError(f"{key} 必须是 {low} 到 {high} 的整数") from None
    if not low <= number <= high:
        raise PromptError(f"{key} 必须是 {low} 到 {high} 的整数")
    return number


def _accounts(value: object) -> list[str]:
    if value is None or value == "":
        return []
    if not isinstance(value, str):
        raise PromptError("accounts 必须是逗号分隔的账套号")
    found: list[str] = []
    for item in _ACCS.split(value.strip()):
        if not _ACC.match(item):
            raise PromptError("accounts 里的账套号必须是三位数字")
        if item not in found:
            found.append(item)
    if len(found) > MAX_ACCOUNTS:
        raise PromptError(f"accounts 一次最多 {MAX_ACCOUNTS} 个账套")
    return found
