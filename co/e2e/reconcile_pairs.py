"""对账配对表（第一部分）：明细账、勾对、成本明细和出纳类只读路由 ↔ U8 报表组件。纯数据，直接改这里补全映射。

每项：我们的路由和参数、U8 报表标识（UAP_Report.ID）和视图（UAP_ReportView.ID）、过滤项（名称与 U8 过滤定义
flt_DefineMeta_Base 的 item/@name 完全一致）、合计项映射（our → U8 列名候选）、行键映射、只读证明用的组件类名。
U8 列名候选取自视图格式（UAP_ReportView.Format 的 DataSource）；首次实跑后按结果表的真实列名补全，
找不到的列记 unmapped（报告里列出，不判失败）。周期型过滤项（reftype 22）无枚举时传 yyyymm，枚举 1–12 时传月份数字。
"""

from __future__ import annotations

from co.e2e.reconcile_model import COUNT, COUNT_INFO, QTY, Ctx, Pair, Total

# 明细账类报表里不是凭证行的汇总行（U8 摘要列的标准文字）。
LEDGER_SUMMARY_ROWS = ("期初余额", "上年结转", "本月合计", "本年累计", "当月累计", "当前合计", "当前累计", "期末余额")


def month_dates(ctx: Ctx) -> list[str]:
    return [ctx.period.first, ctx.period.last]


def date_params(ctx: Ctx, **extra: object) -> dict:
    out: dict = {"date_from": ctx.period.first, "date_to": ctx.period.last}
    out.update(extra)
    return out


def period_params(ctx: Ctx, **extra: object) -> dict:
    out: dict = {"fiscal_year": ctx.period.year, "period_from": ctx.period.month, "period_to": ctx.period.month}
    out.update(extra)
    return out


def month_pair(ctx: Ctx) -> list[str]:
    return [str(ctx.period.month), str(ctx.period.month)]


def yyyymm_pair(ctx: Ctx) -> list[str]:
    return [ctx.period.yyyymm, ctx.period.yyyymm]


def dotted_month_pair(ctx: Ctx) -> list[str]:
    # 科目明细账（ClsKMMX）的 month 要写成 yyyy.mm；yyyymm、月份数字只返回一行期初。
    label = f"{ctx.period.year:04d}.{ctx.period.month:02d}"
    return [label, label]


SA_DISPATCH = "SA[__]发货单开票收款勾对表"
IA_JOURNAL = "IA[__]流水账"
IA_LEDGER = "IA[__]700718ac-fdb4-4e13-bf96-b4d030b5db96"
IA_LEDGER_VIEW = "5a981275-adff-473e-b77a-a42f22cad8fb"
IA_EN_SUMMARY = "IA[__]发出商品汇总表"
IA_EN_VIEW = "463aeba9-82f2-4631-8266-a7c591efefb6"
MO_LINES = "MO[__]MO04002"
CA_FINISHED = "CA[__]010589dc-2448-4a7e-8ec7-4066af83e0b0"
CA_FINISHED_VIEW = "70a2b34f-c3b9-4c6a-a2b2-c736f3f6bdfb"
CA_WIP = "CA[__]402c4f96-c5ed-4070-977b-7eb31475659c"
CA_WIP_VIEW = "1dfa3037-4d2c-44ad-ac99-a56508770336"
GL_KMMX = "GL[__]46f7a628-6987-461d-b387-98ea140c57ab"
GL_KMMX_VIEW = "11805234-755a-4991-a315-ae0c2d40df71"
GL_FUNDS = "GL[__]c57b62af-7b59-4227-85ce-6b44c28eb436"
GL_FUNDS_VIEW = "64802c6c-d1e6-46a7-8b58-df6e4e9a5fad"

# 科目明细账（ClsKMMX）：借方 md、贷方 mc（本币）；外币 md_f、mc_f。
KMMX_TOTALS = (
    Total("debit", "sum:debit", ("md", "借方金额", "借方")),
    Total("credit", "sum:credit", ("mc", "贷方金额", "贷方")),
)
KMMX_SKIP = ((("cdigest", "摘要"), LEDGER_SUMMARY_ROWS),)
KMMX_GRAIN = "我们只列凭证行；U8 明细账另有期初、本月合计、本年累计行（已按摘要去掉）。行数只记录"


def _diary(ctx: Ctx, sample: str) -> dict:
    return period_params(ctx, code=ctx.sample(sample), include_sub=False, limit=1000)


def _kmmx(ctx: Ctx, sample: str) -> dict:
    return {"ckmcode": ctx.sample(sample), "month": dotted_month_pair(ctx)}


NEW_PAIRS: tuple[Pair, ...] = (
    Pair(
        id="dispatch_match", title="发货单开票收款勾对", route="reports/dispatch_match",
        params=lambda c: date_params(c, include_closed=True, limit=1000),
        report=SA_DISPATCH, view=SA_DISPATCH, filters=lambda c: {"dDate": month_dates(c)},
        family="SaleReport.ClsReportDaoConsignment",
        totals=(
            Total("count", "totals.count", (), COUNT),
            Total("shipped_qty", "totals.shipped_qty", ("发货数量",), QTY),
            Total("shipped_nat_amount", "totals.shipped_nat_amount", ("发货含税金额本币",)),
            Total("invoiced_qty", "totals.invoiced_qty", ("开票数量",), QTY),
            Total("invoiced_nat_amount", "totals.invoiced_nat_amount", ("开票金额本币",)),
            Total("received_nat_amount", "totals.received_nat_amount", ("回款金额本币",)),
        ),
        keys=("id", "line_id"), u8_keys=(("dlid", "DLID"), ("idlsid", "iDLsID")),
        grain="发货单行；U8 缺省也含未审核单据时（cverifier 未设）两边可能差未审核行",
    ),
    Pair(
        id="ia_journal", title="存货流水账", route="reports/ia_journal",
        params=lambda c: period_params(c, date_from=c.period.first, date_to=c.period.last, limit=1000),
        report=IA_JOURNAL, view=IA_JOURNAL,
        filters=lambda c: {"dVouDate": month_dates(c), "vouEstate": "已记账单据"},
        family="IARep.ClsWtInfo",
        totals=(
            Total("in_qty", "totals.in_qty", ("收入数量",), QTY),
            Total("in_amt", "totals.in_amt", ("收入金额",)),
            Total("out_qty", "totals.out_qty", ("发出数量",), QTY),
            Total("out_amt", "totals.out_amt", ("发出金额",)),
        ),
        keys=("line_id",), u8_keys=(("AutoID", "autoid"),), count=COUNT_INFO,
        grain="我们按会计期间（iMonth）且单据日期在本月；U8 按单据日期（dVouDate）。单据日期与期间不同月的行两边不同",
    ),
    Pair(
        id="ia_ledger", title="存货明细账", route="reports/ia_ledger",
        params=lambda c: period_params(c, inv=c.sample("inv"), limit=1000),
        report=IA_LEDGER, view=IA_LEDGER_VIEW,
        filters=lambda c: {"A.cInvCode": c.sample("inv"), "A.imonth": month_pair(c), "CostItem": "总成本"},
        family="USCASCReport.clsIaSubsidiaryRpt",
        totals=(
            Total("in_qty", "period_in_qty", ("R_Qty",), QTY),
            Total("in_amt", "period_in_amt", ("R_Total_RealCost", "R_Total_StanCost")),
            Total("out_qty", "period_out_qty", ("D_Qty",), QTY),
            Total("out_amt", "period_out_amt", ("D_Total_RealCost", "D_Total_StanCost")),
        ),
        count=COUNT_INFO, needs=("inv",),
        grain="一个存货一个月；U8 明细账可能另有期初、合计行",
    ),
    Pair(
        id="ia_en_summary", title="发出商品汇总表", route="reports/ia_en_summary",
        params=lambda c: period_params(c, limit=1000),
        report=IA_EN_SUMMARY, view=IA_EN_VIEW,
        filters=lambda c: {"iYear": str(c.period.year), "Ia_Ensubsidiary.dVouDate": month_dates(c)},
        family="IARep.clsFCSumInfo",
        totals=(
            Total("opening", "totals.opening", ("Q_Quantity",), QTY),
            Total("opening_amt", "totals.opening_amt", ("Q_Price",)),
            Total("in_qty", "totals.in_qty", ("R_Quantity",), QTY),
            Total("in_amt", "totals.in_amt", ("R_Price",)),
            Total("out_qty", "totals.out_qty", ("D_Quantity",), QTY),
            Total("out_amt", "totals.out_amt", ("D_Price",)),
            Total("closing", "totals.closing", ("E_Quantity",), QTY),
            Total("closing_amt", "totals.closing_amt", ("E_Price",)),
        ),
        count=COUNT_INFO,
        grain="我们按存货 + 仓库 + 客户汇总；U8 视图按单据分行。U8 按单据日期，我们按期间",
    ),
    Pair(
        id="mo_lines", title="生产订单明细表", route="reports/mo_lines",
        params=lambda c: date_params(c, date_field="start", status=["open"], limit=1000),
        report=MO_LINES, view=MO_LINES, filters=lambda c: {"mom_morder.StartDate": month_dates(c)},
        family="U8MReportShow.clsDataAccess",
        totals=(Total("count", "count", (), COUNT), Total("qty", "sum:qty", ("生产订单数量",), QTY)),
        keys=("mo_id", "line_id"), u8_keys=(("MoId",), ("MoDId",)),
        grain="已审核未关闭的生产订单行，按开工日期（U8 报表只列这些行）",
    ),
    Pair(
        id="cost_finished", title="完工产品成本明细", route="reports/cost_finished",
        params=lambda c: period_params(c, by="item", include_zero=True, limit=2000),
        report=CA_FINISHED, view=CA_FINISHED_VIEW,
        filters=lambda c: {"iperiod": yyyymm_pair(c), "iShowType": "2", "iCbxx": "2", "iRevertWay": "0"},
        family="U8CAReport.clsRptMxFin",
        totals=(Total("fin_amt", "totals.fin_amt", ("iAmo",)),),
        keys=("inv_code", "batch", "item_code"), u8_keys=(("invcode",), ("cbatch",), ("camoid",)),
        count=COUNT_INFO, grain="期间 × 成本对象 × 批号 × 成本项目，含零金额行（include_zero）；totals 取第一页",
    ),
    Pair(
        id="cost_wip", title="在产品成本明细", route="reports/cost_wip",
        params=lambda c: period_params(c, by="item", include_zero=True, limit=2000),
        report=CA_WIP, view=CA_WIP_VIEW,
        filters=lambda c: {"iperiod": c.period.yyyymm, "iShowType": "2", "iCbxx": "2", "iRevertWay": "0"},
        family="U8CAReport.clsRptMxOnp",
        totals=(Total("wip_amt", "totals.wip_amt", ("iAmo",)),),
        keys=("inv_code", "batch", "item_code"), u8_keys=(("invcode",), ("cbatch",), ("camoid",)),
        count=COUNT_INFO, grain="同完工产品成本明细",
    ),
    Pair(
        id="bank_diary", title="银行日记账 ↔ 科目明细账", route="reports/bank_diary",
        params=lambda c: _diary(c, "bank_code"), report=GL_KMMX, view=GL_KMMX_VIEW,
        filters=lambda c: _kmmx(c, "bank_code"), family="GLReportService.ClsKMMX",
        totals=KMMX_TOTALS, count=COUNT_INFO, grain=KMMX_GRAIN, needs=("bank_code",), u8_skip=KMMX_SKIP,
    ),
    Pair(
        id="cash_diary", title="现金日记账 ↔ 科目明细账", route="reports/cash_diary",
        params=lambda c: _diary(c, "cash_code"), report=GL_KMMX, view=GL_KMMX_VIEW,
        filters=lambda c: _kmmx(c, "cash_code"), family="GLReportService.ClsKMMX",
        totals=KMMX_TOTALS, count=COUNT_INFO, grain=KMMX_GRAIN, needs=("cash_code",), u8_skip=KMMX_SKIP,
    ),
)

# 资金日报：U8 组件 ClsRptDailyFund 的数据源不是临时表，通用报表接口暂不能运行（422 report_not_runnable）。
# 先不放进配对表（reconcile_pairs_more.NO_COUNTERPART 有标记）；接口支持后加回 NEW_PAIRS。
FUNDS_DAILY_PAIR = Pair(
    id="funds_daily", title="资金日报", route="reports/funds_daily",
    params=lambda c: {"date": c.period.last, "kind": "both", "activity": "all"},
    report=GL_FUNDS, view=GL_FUNDS_VIEW,
    # bvouch 0 = 不含未记账凭证（同 include_unposted=false），bvis 1 = 缺省「是」；传枚举值，不靠 XML 缺省文字。
    filters=lambda c: {"ddatetime": c.period.last, "igrade": ["1", "9"], "bvouch": "0", "bvis": "1"},
    family="gl_report.ClsRptDailyFund",
    totals=(
        Total("debit", "totals.debit", ("md", "借方金额", "今日借方")),
        Total("credit", "totals.credit", ("mc", "贷方金额", "今日贷方")),
        Total("closing", "totals.closing", ("me", "今日余额", "余额")),
    ),
    count=COUNT_INFO, grain="一天；我们逐级汇总到上级科目，U8 按级次列示。合计只取末级时需在首次实跑后调整",
)
