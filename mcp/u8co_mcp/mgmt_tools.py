"""经营管理查询工具（u8_mgmt_*）的定义：名称、参数 schema 和说明。

请求体、令牌声明检查见 mgmt。所有工具只读，共用同一组基础参数（账套、会计年度、期间、是否合并）。
"""

from __future__ import annotations

from u8co_mcp.config import MAX_ACCOUNTS, MgmtConfig

# 期间起点缺省为 1（年初）的工具：资产负债表和比率看期初到期末，不是单月
START_OF_YEAR = frozenset({"u8_mgmt_bs", "u8_mgmt_ratios"})


def _int(low: int, high: int, description: str) -> dict:
    return {"type": "integer", "minimum": low, "maximum": high, "description": description}


def _base_props(mgmt: MgmtConfig) -> dict:
    accs = [item.acc for item in mgmt.accounts]
    return {
        "accounts": {
            "type": "array",
            "items": {"type": "string", "enum": accs},
            "minItems": 1,
            "maxItems": MAX_ACCOUNTS,
            "description": (
                f"账套号，可选 {'、'.join(accs)}，一次最多 {MAX_ACCOUNTS} 个、不能重复；"
                "缺省为配置的账套中令牌有权限的全部账套"
            ),
        },
        "fiscal_year": _int(2000, 2099, "会计年度，如 2026"),
        "period_from": _int(1, 12, "起始会计期间 1 到 12，缺省等于 period_to"),
        "period_to": _int(1, 12, "截止会计期间 1 到 12"),
        "consolidate": {
            "type": "boolean",
            "description": "多账套时是否合并（抵销公司间往来和内部收入成本），缺省 true",
        },
    }


def _tool(name: str, title: str, description: str, mgmt: MgmtConfig, extra: dict | None = None) -> dict:
    props = _base_props(mgmt)
    props.update(extra or {})
    schema = {
        "type": "object",
        "properties": props,
        "required": ["fiscal_year", "period_to"],
        "additionalProperties": False,
    }
    return {
        "name": name,
        "title": title,
        "description": description,
        "inputSchema": schema,
        "annotations": {"readOnlyHint": True, "openWorldHint": True},
    }


_UNPOSTED = {"type": "boolean", "description": "包括未记账凭证，缺省 false（只算已记账）"}
_COMPARE = {
    "type": "string",
    "enum": ["prior_period", "prior_year"],
    "description": (
        "对比：prior_year 去年同期，prior_period 紧邻的前一个等长期间（须整段在本年度或上年度内）；缺省不对比。"
        "结果多一个 compare 块（本期、上期、差额、差异率）"
    ),
}
_PNL = {
    "include_unposted": _UNPOSTED,
    "dims": {
        "type": "array",
        "items": {"type": "string", "enum": ["dept", "item"]},
        "maxItems": 1,
        "description": '辅助维度：["dept"] 按部门，["item"] 按项目；缺省不分',
    },
    "compare": _COMPARE,
}
_SALES = {
    "group_by": {
        "type": "array",
        "items": {"type": "string", "enum": ["customer", "inventory", "person", "department", "period"]},
        "minItems": 1,
        "maxItems": 5,
        "description": "分组：customer 客户，inventory 存货，person 业务员，department 部门，period 期间；可多选",
    },
    "top": _int(1, 500, "按收入从高到低取前几行，其余合并为「其他」，缺省 200"),
    "compare": _COMPARE,
}
_ARAP = {
    "side": {"type": "string", "enum": ["ar", "ap"], "description": "ar 应收（客户），ap 应付（供应商）"},
    "as_of": {
        "type": "string",
        "minLength": 10,
        "maxLength": 10,
        "description": "截止日期 yyyy-MM-dd，缺省为 period_to 的月末",
    },
    "buckets": {
        "type": "array",
        "items": {"type": "integer", "minimum": 1, "maximum": 3650},
        "minItems": 1,
        "maxItems": 8,
        "description": "账龄分段的天数上限，升序，如 [30, 60, 90, 180]",
    },
    "default_credit_days": _int(0, 3650, "单据没有信用期时按这个天数算到期日"),
}
_FROM_START = _int(1, 12, "起始会计期间 1 到 12，缺省 1（年初，期初数即年初数）")
_BS = {"period_from": _FROM_START, "include_unposted": _UNPOSTED}
OPS_SECTIONS = ("inventory", "production", "quality", "purchase_delivery", "sales_delivery", "backlog")
_OPS = {
    "sections": {
        "type": "array",
        "items": {"type": "string", "enum": list(OPS_SECTIONS)},
        "minItems": 1,
        "maxItems": len(OPS_SECTIONS),
        "description": (
            "要看的部分：inventory 库存呆滞，production 生产，quality 质检，purchase_delivery 采购到货，"
            "sales_delivery 销售发货，backlog 未交订单；缺省全部"
        ),
    },
    "idle_days": _int(30, 1095, "库龄超过这个天数算呆滞，缺省 180"),
    "consolidate": {
        "type": "boolean",
        "description": "多账套时是否合并（数量和金额相加，百分比按合计重算；不抵销公司间往来），缺省 true",
    },
}


def tool_list(mgmt: MgmtConfig) -> list[dict]:
    return _core_tools(mgmt) + _analysis_tools(mgmt)


def _core_tools(mgmt: MgmtConfig) -> list[dict]:
    return [
        _tool(
            "u8_mgmt_overview",
            "经营概览",
            "经营管理：期间关键指标一次给出——收入、毛利及毛利率、净利润、货币资金、应收、应付、逾期应收、"
            "存货金额、应收周转天数（DSO）、应付周转天数（DPO）。多账套按公司间对照合并。只读。",
            mgmt,
        ),
        _tool(
            "u8_mgmt_pnl",
            "利润表（管理口径）",
            "经营管理：按期间的管理利润表（收入、成本、税金、三项费用、营业利润、利润总额、净利润），"
            "取自总账凭证，剔除期间损益结转；多账套合并时抵销内部收入成本；可与去年同期或前一期对比。只读。",
            mgmt,
            _PNL,
        ),
        _tool(
            "u8_mgmt_sales",
            "销售分析",
            "经营管理：销售收入、数量、销售成本、毛利和毛利率，按客户、存货、业务员、部门、期间分组排行，"
            "给出前 5 / 前 10 占比和集中度；可与去年同期或前一期对比。只读。",
            mgmt,
            _SALES,
        ),
        _tool(
            "u8_mgmt_arap",
            "应收应付分析",
            "经营管理：往来单位的余额、逾期金额、按到期日的账龄分段、信用期分布和回款天数；多账套合并时抵销公司间往来。只读。",
            mgmt,
            _ARAP,
        ),
        _tool(
            "u8_mgmt_cash_stock",
            "资金与存货",
            "经营管理：期末货币资金、未到期应收票据、存货金额和数量、本期产量和按供应商的采购额。只读。",
            mgmt,
        ),
    ]


def _analysis_tools(mgmt: MgmtConfig) -> list[dict]:
    return [
        _tool(
            "u8_mgmt_bs",
            "资产负债表",
            "经营管理：资产负债表——资产、负债、所有者权益各行的期初数和期末数（period_from 缺省 1，即年初数），"
            "含合计、是否平衡、未归入任何行的科目，以及流动比率、速动比率、资产负债率等；"
            "多账套合并时抵销公司间往来（不抵销长期股权投资和未实现内部利润）。只读。",
            mgmt,
            _BS,
        ),
        _tool(
            "u8_mgmt_ratios",
            "财务比率",
            "经营管理：偿债（流动、速动、现金比率）、杠杆（资产负债率、产权比率）、盈利（毛利率、净利率、总资产收益率、"
            "净资产收益率）、营运（存货、应收、应付周转天数，现金周期，总资产周转率）比率，并给出计算用的原始数；"
            "period_from 缺省 1（年初）。只读。",
            mgmt,
            _BS,
        ),
        _tool(
            "u8_mgmt_ops",
            "运营指标",
            "经营管理：库存呆滞、生产完工、质检合格率、采购到货准时率、销售发货准时率和未交订单积压；"
            "sections 选部分指标，某一部分取数失败只影响该部分。只读。",
            mgmt,
            _OPS,
        ),
    ]
