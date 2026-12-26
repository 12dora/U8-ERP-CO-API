"""/v1/co/reports/* 只读报表路由。注册见 co_routes.register_co_routes。"""

from u8co_api.co_models_reports import (
    ReportAgingIn,
    ReportAgingOut,
    ReportArapIn,
    ReportArapOut,
    ReportBomIn,
    ReportBomOut,
    ReportCloseStatusIn,
    ReportCloseStatusOut,
    ReportGlAuxIn,
    ReportGlAuxOut,
    ReportGlBalanceIn,
    ReportGlBalanceOut,
)
from u8co_api.co_models_reports_fa import (
    ReportFaChangesIn,
    ReportFaChangesOut,
    ReportFaDepreciationIn,
    ReportFaDepreciationOut,
)
from u8co_api.co_models_reports_detail import (
    ReportArapDetailIn,
    ReportArapDetailOut,
    ReportGlDetailIn,
    ReportGlDetailOut,
)
from u8co_api.co_order_fallback import run_ordered
from u8co_api.co_models_reports_trace import (
    ReportDocTraceIn,
    ReportDocTraceOut,
    ReportOrderExecIn,
    ReportOrderExecOut,
)
from u8co_api.co_models_reports_stock import (
    ReportBatchStockIn,
    ReportBatchStockOut,
    ReportCustomerCreditIn,
    ReportCustomerCreditOut,
    ReportPositionStockIn,
    ReportPositionStockOut,
    ReportPriceListIn,
    ReportPriceListOut,
    ReportStockLedgerIn,
    ReportStockLedgerOut,
    ReportStockSummaryIn,
    ReportStockSummaryOut,
)
from u8co_api.co_models_reports_open import ReportOpeningIn, ReportOpeningOut
from u8co_api.co_models_reports_ready import ReportReadinessIn, ReportReadinessOut
from u8co_api.co_models_reports_writeoff import (
    WRITEOFFS_HELP,
    WRITEOFFS_SUMMARY,
    ReportWriteoffsIn,
    ReportWriteoffsOut,
)
from u8co_api.co_routes_ic import IC_MATCH_ROUTE  # 公司间对账（多账套，runner 自己调桥）
from u8co_api.co_ic_aggregate import run_aggregate  # 多账套汇总
from u8co_api.co_ic_consol import run_consolidation  # 合并报表（往来抵销）
from u8co_api.co_models_ic_reports import (
    AGGREGATE_HELP,
    AGGREGATE_SUMMARY,
    CONSOLIDATION_HELP,
    CONSOLIDATION_SUMMARY,
    IcAggregateIn,
    IcAggregateOut,
    IcConsolidationIn,
    IcConsolidationOut,
)
from u8co_api.co_report_route import TAG_REPORT, report as _report
from u8co_api.co_routes_reports_roles import ROLE_REPORT_ROUTES  # 按角色分族的报表
from u8co_api.co_routes_reports_uap import UAP_REPORT_ROUTES  # 通用报表（U8 报表组件）
from u8co_api.co_table import CoRoute


REPORT_ROUTES = (
    _report(
        "close_status",
        (ReportCloseStatusIn, ReportCloseStatusOut),
        "月结状态",
        "按期间列出各模块（销售、采购、库存、存货核算、总账、应收、应付、成本、固定资产）是否已结账。",
    ),
    _report(
        "gl_balance",
        (ReportGlBalanceIn, ReportGlBalanceOut),
        "科目余额表",
        "发生额及余额表：按科目列出期初、本期、本年累计、期末，默认只含已记账凭证，include_unposted 可计入未记账凭证。",
    ),
    _report(
        "gl_aux_balance",
        (ReportGlAuxIn, ReportGlAuxOut),
        "辅助核算余额表",
        "按科目和辅助项（客户、供应商、部门、个人或项目）列出期初、本期、累计、期末，只含已记账凭证。",
    ),
    _report(
        "arap_balance",
        (ReportArapIn, ReportArapOut),
        "往来余额",
        "按客户（应收）或供应商（应付）列出截至 as_of 的借方、贷方累计和余额，不含应收票据和现金类记录。",
    ),
    _report(
        "arap_aging",
        (ReportAgingIn, ReportAgingOut),
        "账龄分析",
        "按客户或供应商将截至 as_of 的余额划分至账龄区间，未核销的预收、预付单列。",
    ),
    _report(
        "bom",
        (ReportBomIn, ReportBomOut),
        "物料清单",
        "按生效日期读取母件的已审核物料清单，levels 大于 1 时多层展开；该日期没有已审核清单返回 404。",
    ),
    _report(
        "arap_detail",
        (ReportArapDetailIn, ReportArapDetailOut),
        "往来明细账",
        "按客户（应收）或供应商（应付）列出往来明细和滚动余额，核销行缺省不列。",
    ),
    _report(
        "gl_detail",
        (ReportGlDetailIn, ReportGlDetailOut),
        "科目明细账",
        "按期间或日期列出科目的期初、逐条凭证分录和滚动余额，缺省含下级科目且只含已记账凭证。",
    ),
    _report(
        "order_execution",
        (ReportOrderExecIn, ReportOrderExecOut),
        "订单执行",
        "逐行列出销售订单或采购订单的数量、金额和累计执行数，数据权限同该订单类型的列表。",
        run_ordered,
    ),
    _report(
        "doc_trace",
        (ReportDocTraceIn, ReportDocTraceOut),
        "单据追溯",
        "从一张单据出发，列出上游和下游的关联单据；没有数据权限的单据不列出，只计入 omitted，节点数有上限。",
    ),
    _report(
        "stock_ledger",
        (ReportStockLedgerIn, ReportStockLedgerOut),
        "库存台账",
        "列出一个存货在日期区间内的每一行收发，带期初和逐行结存，缺省只含已审核单据。",
    ),
    _report(
        "stock_summary",
        (ReportStockSummaryIn, ReportStockSummaryOut),
        "收发存汇总表",
        "按存货（缺省再按仓库）汇总日期区间的期初、入库、出库、结存数量，缺省只含已审核单据。",
    ),
    _report(
        "position_stock",
        (ReportPositionStockIn, ReportPositionStockOut),
        "货位存量",
        "按货位列出存货、批次的结存数量，只含已指定货位的部分。",
    ),
    _report(
        "batch_stock",
        (ReportBatchStockIn, ReportBatchStockOut),
        "批次存量",
        "按仓库、存货、批号汇总现存量，带生产日期和失效日期；expiring_before 用于保质期预警。",
    ),
    _report(
        "customer_credit",
        (ReportCustomerCreditIn, ReportCustomerCreditOut),
        "客户信用",
        "列出客户的信用额度、信用期限、信用等级和信用占用；受控客户另给可用额度 available。",
    ),
    _report(
        "price_list",
        (ReportPriceListIn, ReportPriceListOut),
        "价格表",
        "列出客户价格表、存货价格表或供应商存货价格表，缺省只列 as_of 当天有效的价格。",
    ),
    _report(
        "opening_balance",
        (ReportOpeningIn, ReportOpeningOut),
        "期初余额",
        "按模块（库存、应收应付、总账）列出期初余额和期初是否已记账（posted）；只读，不录入期初。",
    ),
    # 核销记录（co_models_reports_writeoff）。
    _report("arap_writeoffs", (ReportWriteoffsIn, ReportWriteoffsOut), WRITEOFFS_SUMMARY, WRITEOFFS_HELP),
    _report(
        "account_readiness",
        (ReportReadinessIn, ReportReadinessOut),
        "账套体检",
        "检查账套是否具备各接口所需的模块与基础设置，每项给出结论和修复提示；问题只记在 checks 里，HTTP 仍是 200。",
    ),
    # 固定资产（co_models_reports_fa）。
    _report(
        "fa_changes",
        (ReportFaChangesIn, ReportFaChangesOut),
        "固定资产变动单",
        "列出固定资产变动单（原值增减、计提减值准备、部门转移等），每张另带部门明细，可按卡片、单号、类型过滤。",
    ),
    _report(
        "fa_depreciation",
        (ReportFaDepreciationIn, ReportFaDepreciationOut),
        "固定资产折旧",
        "按卡片和期间列出已计提的折旧：当月折旧、月末累计折旧、月折旧率和月初原值。",
    ),
    # 公司间对账（co_routes_ic）。
    IC_MATCH_ROUTE,
    # 多账套汇总、合并报表（co_ic_aggregate、co_ic_consol）：runner 按账套调内层报表，bridge_path 只是分类。
    CoRoute(
        "/v1/co/reports/aggregate",
        "/v1/reports/aggregate",
        IcAggregateIn,
        IcAggregateOut,
        AGGREGATE_SUMMARY,
        AGGREGATE_HELP,
        "coReportAggregate",
        "co:reports/aggregate",
        TAG_REPORT,
        runner=run_aggregate,
    ),
    CoRoute(
        "/v1/co/reports/consolidation",
        "/v1/reports/consolidation",
        IcConsolidationIn,
        IcConsolidationOut,
        CONSOLIDATION_SUMMARY,
        CONSOLIDATION_HELP,
        "coReportConsolidation",
        "co:reports/consolidation",
        TAG_REPORT,
        runner=run_consolidation,
        keep_null=True,
    ),
) + ROLE_REPORT_ROUTES + UAP_REPORT_ROUTES
