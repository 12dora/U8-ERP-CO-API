"""对账配对表（第二部分）：已有的只读路由 ↔ U8 报表组件、内部恒等式、没有 U8 对应报表的路由，以及按编号查找。

没有对应报表的路由（NO_COUNTERPART）不参加对账；U8 里有对应报表但还没配对的列在 NOT_PAIRED。
"""

from __future__ import annotations

from co.e2e.reconcile_model import COUNT, COUNT_INFO, QTY, Internal, NoCounterpart, Pair, Total
from co.e2e.reconcile_pairs import (
    GL_KMMX,
    GL_KMMX_VIEW,
    KMMX_GRAIN,
    KMMX_SKIP,
    KMMX_TOTALS,
    NEW_PAIRS,
    date_params,
    dotted_month_pair,
    month_dates,
    month_pair,
    period_params,
    yyyymm_pair,
)

SA_ORDER_EXEC = "SA[__]订单执行统计表"
MO_PROGRESS = "MO[__]MO04005"
CA_UNIT = "a4e515e6-2f8c-48c8-a14b-482c59c886d3"
CA_UNIT_VIEW = "38c4f5f1-a3cc-41ec-931d-f13ae4ab43fb"
ST_SUMMARY = "ST[__]bc320814-0086-413b-9d4c-b4a26e7f3aa4"
ST_SUMMARY_VIEW = "0c74b9f9-d4a0-43d5-ac1d-ba1c9cb26a69"
IA_SUMMARY = "a561c98b-009e-42bd-bee6-3763c2094420"
IA_SUMMARY_VIEW = "05930d67-c26b-4493-a373-e695d1132201"

EXISTING_PAIRS: tuple[Pair, ...] = (
    Pair(
        id="gl_detail", title="科目明细账", route="reports/gl_detail",
        params=lambda c: period_params(c, code=c.sample("bank_code"), include_sub=False, limit=1000),
        report=GL_KMMX, view=GL_KMMX_VIEW,
        filters=lambda c: {"ckmcode": c.sample("bank_code"), "month": dotted_month_pair(c)},
        family="GLReportService.ClsKMMX",
        totals=(
            Total("debit", "total_debit", KMMX_TOTALS[0].u8),
            Total("credit", "total_credit", KMMX_TOTALS[1].u8),
        ),
        count=COUNT_INFO, grain=KMMX_GRAIN, needs=("bank_code",), u8_skip=KMMX_SKIP,
    ),
    Pair(
        id="order_execution", title="销售订单执行统计表", route="reports/order_execution",
        params=lambda c: date_params(c, type="sale_order", limit=1000),
        report=SA_ORDER_EXEC, view=SA_ORDER_EXEC, filters=lambda c: {"[SO_SOMAIN].[dDate]": month_dates(c)},
        family="SaleReport.clsReportDDZXTJB",
        totals=(
            Total("count", "count", (), COUNT),
            Total("qty", "sum:qty", ("数量",), QTY),
            Total("amount", "sum:amount", ("价税合计",)),
            Total("shipped_qty", "sum:shipped_qty", ("累计发货数量",), QTY),
            Total("invoiced_qty", "sum:invoiced_qty", ("累计开票数量",), QTY),
        ),
        keys=("id", "line_id"), u8_keys=(("ID",), ("isosid",)),
        grain="销售订单行，按订单日期；U8 缺省只列母件（bchilditem）",
    ),
    Pair(
        id="mo_progress", title="生产订单完工状况", route="reports/mo_progress",
        params=lambda c: date_params(c, limit=2000), report=MO_PROGRESS, view=MO_PROGRESS,
        filters=lambda c: {}, family="U8MReportShow.clsDataAccess",
        totals=(
            Total("count", "count", (), COUNT),
            Total("qty", "sum:qty", ("生产订单数量",), QTY),
            Total("qualified_in", "sum:qualified_in", ("入库数量",), QTY),
        ),
        keys=("mo_code", "mo_line"), u8_keys=(("生产订单号码",), ("行号",)),
        grain="生产订单行，按制单日期；U8 只能按完工日期过滤，所以不带日期运行、再按制单日期列取本期的行",
        u8_window=("CreateDate", "制单日期"),
    ),
    Pair(
        id="cost_unit", title="完工产品单位成本 ↔ 完工产品成本汇总表", route="reports/cost_unit",
        params=lambda c: period_params(c), report=CA_UNIT, view=CA_UNIT_VIEW,
        filters=lambda c: {"iperiod": yyyymm_pair(c)}, family="U8CAReport.clsRptSumFin",
        totals=(Total("qty", "sum:qty", ("ioutput",), QTY),),
        count=COUNT_INFO, grain="我们每个（产品，期间）一行；U8 按成本对象（批号、生产订单）分行",
    ),
    Pair(
        id="stock_summary_ia", title="收发存汇总表（存货核算金额）", route="reports/stock_summary",
        # nonzero=false：只调金额、数量为 0 的出入库调整也要算进来（U8 同样列出）。
        params=lambda c: date_params(c, by_wh=True, include_amount=True, nonzero=False, limit=1000),
        report=IA_SUMMARY, view=IA_SUMMARY_VIEW,
        # 不给 vouEstate 时组件返回 0 行；只取已记账单据，同 IA_Summary 的口径。
        filters=lambda c: {"dVouDate": month_dates(c), "vouEstate": "已记账单据"},
        family="IARep.clsSfcSuminfo",
        totals=(
            Total("in_amt", "sum:in_amt", ("InPrice", "入库金额")),
            Total("out_amt", "sum:out_amt", ("OutPrice", "出库金额")),
        ),
        count=COUNT_INFO,
        grain="金额取自存货核算月汇总（整月、已记账）；U8 按存货、单据类型、收发类别分行，期初金额在每行重复、没有结存列；只比本期入库、出库金额",
    ),
)

# 收发存汇总表（库存）：U8 组件 USSTReport.clsRepSFC 在这些账套上报错（502，「对象名 'RdRecord' 无效」，库里只有
# RdRecord01 等分表），不放进配对表；金额由 stock_summary_ia 核对。组件可用后加回 EXISTING_PAIRS。
ST_SUMMARY_PAIR = Pair(
    id="stock_summary", title="收发存汇总表（库存）", route="reports/stock_summary",
    params=lambda c: date_params(c, by_wh=True, limit=1000), report=ST_SUMMARY, view=ST_SUMMARY_VIEW,
    filters=lambda c: {"dDate": month_dates(c)}, family="USSTReport.clsRepSFC",
    totals=(
        Total("opening", "sum:opening", ("iQCJCSL", "期初数量"), QTY),
        Total("in_qty", "sum:in_qty", ("iRKSL", "入库数量"), QTY),
        Total("out_qty", "sum:out_qty", ("iCKSL", "出库数量"), QTY),
        Total("closing", "sum:closing", ("iJCSL", "结存数量"), QTY),
    ),
    count=COUNT_INFO, grain="存货 + 仓库；我们缺省去掉全零行、只算已审核单据",
)

INTERNALS: tuple[Internal, ...] = (
    Internal(
        id="cash_flow_identity", title="现金流量明细 Σ = 现金流量统计", kind="cash_flow",
        routes=("cash_flow_detail", "cash_flow"),
        note="cash_flow_detail 按（项目，期间）求和等于 cash_flow 的 items[].periods，同一 include_unposted",
    ),
    Internal(
        id="arap_pending_vouchers", title="待制单清单可制单、张数与结账检查一致", kind="arap_pending",
        routes=("arap_pending_vouchers", "close_check"),
        note="每个可制单项在预演中被 arap/voucher 或 arap/process/voucher 接受；counts.bill 等于 close_check 的 unvouchered_ar/ap",
    ),
)

_NONE = "U8 没有对应的报表组件"
NO_COUNTERPART: tuple[NoCounterpart, ...] = (
    NoCounterpart("funds_daily", "U8 资金日报组件的数据源不是临时表，通用报表接口暂不能运行（422 report_not_runnable）"),
    NoCounterpart("cash_flow_detail", "GL1301 现金流量明细表是界面窗体，不是 UAP 报表；用内部恒等式核对"),
    NoCounterpart("cash_flow_vouchers", "GL0214 凭证查询是界面窗体，不是 UAP 报表"),
    NoCounterpart("cash_flow", "现金流量统计表不是 UAP 报表；用内部恒等式核对"),
    NoCounterpart("arap_pending_vouchers", "生成凭证工作清单没有报表组件；用预演核对"),
    NoCounterpart("options", "选项不是报表"),
    NoCounterpart("mo_consumption", _NONE),
    NoCounterpart("ca_inputs", "成本核算期间数据是录入窗体"),
    NoCounterpart("stock_ledger", "库存台账是界面窗体（ST_Report_BCB）"),
    NoCounterpart("ia_anomalies", _NONE),
    NoCounterpart("production_daily", _NONE),
    NoCounterpart("close_status", _NONE),
    NoCounterpart("close_check", "结账检查；作为 arap_pending_vouchers 的对照"),
    NoCounterpart("gl_balance", "余额表还没有核对过对应的 UAP 报表"),
    NoCounterpart("bom", _NONE),
    NoCounterpart("doc_trace", _NONE),
    NoCounterpart("opening_balance", _NONE),
    NoCounterpart("fa_changes", _NONE),
    NoCounterpart("fa_depreciation", _NONE),
    NoCounterpart("account_readiness", _NONE),
    NoCounterpart("arap_writeoffs", _NONE),
    NoCounterpart("sales_otif", _NONE),
    NoCounterpart("mgmt/pnl", "经营管理汇总"),
    NoCounterpart("mgmt/meta", "经营管理汇总"),
    NoCounterpart("mgmt/cash_stock", "经营管理汇总"),
    NoCounterpart("mgmt/sales", "经营管理汇总"),
    NoCounterpart("mgmt/arap_terms", "经营管理汇总"),
)

# U8 里有对应的 UAP 报表、还没有配对的路由。
NOT_PAIRED: tuple[str, ...] = (
    "open_orders", "stock_age", "arap_balance", "arap_aging", "arap_detail", "customer_credit", "price_list",
    "sales_price_history", "customer_churn", "purchase_analysis", "arrival_otif", "position_stock", "batch_stock",
    "purchase_price_history", "inspection_pending", "unbilled_receipts", "purchase_receipts_daily",
)

ALL_PAIRS: tuple[Pair, ...] = NEW_PAIRS + EXISTING_PAIRS


def all_ids() -> tuple[str, ...]:
    return tuple(pair.id for pair in ALL_PAIRS) + tuple(item.id for item in INTERNALS)


def resolve(names: list[str]) -> list[str]:
    """--pair 的编号 → 去重后按表中顺序的编号。未知编号抛 ValueError。"""
    known = all_ids()
    unknown = [name for name in names if name not in known]
    if unknown:
        raise ValueError("未知的配对 " + "、".join(unknown) + "；--list 列出全部")
    return [one for one in known if one in set(names)]


def find_pair(pair_id: str) -> Pair | None:
    return next((pair for pair in ALL_PAIRS if pair.id == pair_id), None)


def find_internal(item_id: str) -> Internal | None:
    return next((item for item in INTERNALS if item.id == item_id), None)


def covered_routes() -> set[str]:
    """有配对、内部核对或无对应标记的路由名（不带 reports/ 前缀）。"""
    names = {pair.route.split("reports/", 1)[-1] for pair in ALL_PAIRS}
    for item in INTERNALS:
        names.update(item.routes)
    names.update(mark.route for mark in NO_COUNTERPART)
    return names
