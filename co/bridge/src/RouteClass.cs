using System;

namespace U8Co
{
    // 读线程池的路由名单。只收处理函数只跑 SQL、不碰 ctx.Session 和 U8 COM 的路由；
    // 需要登录对象上别的东西（userToken、cEmployeeId、CO 组件）的留在写线程池。
    // 加一条路由就是加一行：{ 路径, 单据类型 }，类型写 "*" 表示该路由的所有类型（含不带类型的请求）。
    internal static class RouteClass
    {
        const string Any = "*";
        const string LoadPath = "/u8co/v1/vouchers/load";

        static readonly string[][] SqlReads = new string[][]
        {
            // VoucherRead.Load → SqlRead.Load：表头、表体、HeadRow / 生产订单子件，全是 SQL。
            new string[] { "/u8co/v1/vouchers/load", "purchase_invoice" },
            new string[] { "/u8co/v1/vouchers/load", "production_order" },
            // VoucherRead.Load → BomRead.Load：物料清单表头、子件，全是 SQL。
            new string[] { "/u8co/v1/vouchers/load", "bom" },
            // VoucherRead.Load → PuSettleRead.Load：采购结算单表头、表体与入库 / 发票对照，全是 SQL。
            new string[] { "/u8co/v1/vouchers/load", PuSettleRead.KindName },
            // VoucherRead.Load → IaAdjustRead / InvPriceAdjustRead：出入库调整单、存货调价单的表头和表体，全是 SQL。
            new string[] { "/u8co/v1/vouchers/load", IaAdjustRead.KindName },
            new string[] { "/u8co/v1/vouchers/load", InvPriceAdjustRead.KindName },
            // VoucherRead.Load → ReturnsApplyRead：退货申请单表头和表体，全是 SQL。
            new string[] { "/u8co/v1/vouchers/load", ReturnsApplyRead.KindName },
            // VoucherRead.Load → PositionAdjust.Load：货位调整单表头、表体、货位台账，全是 SQL。
            new string[] { "/u8co/v1/vouchers/load", PositionAdjust.KindName },
            // VoucherRead.Load → QmRead.Load + WfState.Describe：SQL。没有登录时不查弃审次数，它不在响应里。
            new string[] { "/u8co/v1/vouchers/load", "qm_incoming_check" },
            new string[] { "/u8co/v1/vouchers/load", "qm_product_check" },
            new string[] { "/u8co/v1/vouchers/load", "qm_incoming_reject" },
            new string[] { "/u8co/v1/vouchers/load", "qm_product_reject" },
            // VoucherRead.Load → QmRead.Load → QmInspect.Load：报检单只查表，没有审批状态。
            new string[] { "/u8co/v1/vouchers/load", "qm_incoming_inspect" },
            new string[] { "/u8co/v1/vouchers/load", "qm_product_inspect" },
            // 其他报检单（QmInspect）、其他检验单（QmRead，不接审批流，不查 wf）：SQL。
            new string[] { "/u8co/v1/vouchers/load", "qm_other_inspect" },
            new string[] { "/u8co/v1/vouchers/load", "qm_other_check" },
            // Workflow.State / History → WfState.Load / History：SQL，同上。
            new string[] { "/u8co/v1/workflow/state", Any },
            new string[] { "/u8co/v1/workflow/history", Any },
            // 总账凭证读取与列表（GlRoutes）、档案读取与列表（ArcRoutes）、单据列表与现存量（ListRoutes）。
            // 这些处理函数只能用 ctx.Conn 和 ctx.OperatorName，不能碰 ctx.Session。
            new string[] { "/u8co/v1/gl/vouchers/load", Any },
            new string[] { "/u8co/v1/gl/vouchers/list", Any },
            // 凭证摘要（GlDigest，事件源）：只用 ctx.Conn、登录日期和权限快照。
            new string[] { GlDigest.Path, Any },
            new string[] { "/u8co/v1/archives/get", Any },
            new string[] { "/u8co/v1/archives/list", Any },
            new string[] { "/u8co/v1/vouchers/list", Any },
            new string[] { "/u8co/v1/stock/current", Any },
            new string[] { "/u8co/v1/stock/position_moves", Any },
            // 序列号状态与单据历史（ListSn*.cs）：只用 ctx.Conn 和权限快照。
            new string[] { ListSn.StatePath, Any },
            new string[] { ListSn.HistoryPath, Any },
            // 只读报表（Reports*.cs）：全是 SQL，只用 ctx.Conn 和登录日期。
            new string[] { "/u8co/v1/reports/close_status", Any },
            new string[] { "/u8co/v1/reports/gl_balance", Any },
            new string[] { "/u8co/v1/reports/gl_aux_balance", Any },
            new string[] { "/u8co/v1/reports/arap_balance", Any },
            new string[] { "/u8co/v1/reports/arap_aging", Any },
            new string[] { "/u8co/v1/reports/bom", Any },
            new string[] { "/u8co/v1/reports/arap_detail", Any },
            new string[] { "/u8co/v1/reports/gl_detail", Any },
            new string[] { "/u8co/v1/reports/order_execution", Any },
            new string[] { "/u8co/v1/reports/doc_trace", Any },
            // 库存与销售支持报表（ReportsStock*.cs、ReportsCredit.cs、ReportsPrice.cs）：只用 ctx.Conn、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/stock_ledger", Any },
            new string[] { "/u8co/v1/reports/stock_summary", Any },
            new string[] { "/u8co/v1/reports/position_stock", Any },
            new string[] { "/u8co/v1/reports/batch_stock", Any },
            new string[] { "/u8co/v1/reports/customer_credit", Any },
            new string[] { "/u8co/v1/reports/price_list", Any },
            // 固定资产变动单、折旧（ReportsFa*.cs）：只用 ctx.Conn、登录日期和权限快照。
            new string[] { ReportsFaReq.ChangesPath, Any },
            new string[] { ReportsFaReq.DeprPath, Any },
            // 经营管理（总账口径，ReportsMgmt*.cs）：只用 ctx.Conn、账套号、登录日期和权限快照。
            new string[] { ReportsMgmtGlReq.PnlPath, Any },
            new string[] { ReportsMgmtGlReq.MetaPath, Any },
            new string[] { ReportsMgmtGlReq.CashPath, Any },
            // 经营管理销售分析、往来账期（ReportsMgmtSales*.cs、ReportsMgmtArap*.cs）：只用 ctx.Conn、账套号、登录日期和权限快照。
            new string[] { ReportsMgmtSalesReq.Path, Any },
            new string[] { ReportsMgmtArapReq.Path, Any },
            // 质量统计（ReportsQm*.cs）：只用 ctx.Conn、账套号、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/qm_indicators", Any },
            new string[] { "/u8co/v1/reports/qm_pass_rate", Any },
            // 生产日报、生产订单完工与用料（ReportsMfg*.cs）：只用 ctx.Conn、账套号、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/production_daily", Any },
            new string[] { "/u8co/v1/reports/mo_progress", Any },
            new string[] { "/u8co/v1/reports/mo_consumption", Any },
            // 生产订单明细（ReportsMfgMoLines*.cs）：同上。
            new string[] { "/u8co/v1/reports/mo_lines", Any },
            // 生产订单子件明细、用料检查（ReportsMfgAlloc*.cs、ReportsMfgMaterial.cs）：同上。
            new string[] { "/u8co/v1/reports/mo_allocations", Any },
            new string[] { "/u8co/v1/reports/material_check", Any },
            // 库龄分析（ReportsStockAge*.cs）：只用 ctx.Conn、账套号、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/stock_age", Any },
            // 库存展望（ReportsStockForecast*.cs）：同上。
            new string[] { "/u8co/v1/reports/stock_forecast", Any },
            // 采购类报表（ReportsPu*.cs）：只用 ctx.Conn、账套号、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/purchase_analysis", Any },
            new string[] { "/u8co/v1/reports/arrival_otif", Any },
            new string[] { "/u8co/v1/reports/purchase_price_history", Any },
            new string[] { "/u8co/v1/reports/inspection_pending", Any },
            new string[] { "/u8co/v1/reports/unbilled_receipts", Any },
            new string[] { "/u8co/v1/reports/purchase_receipts_daily", Any },
            // 销售订单执行、单据历史价格、客户流失（ReportsSa*.cs）：只用 ctx.Conn、账套号、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/open_orders", Any },
            new string[] { "/u8co/v1/reports/sales_price_history", Any },
            new string[] { "/u8co/v1/reports/customer_churn", Any },
            // 发货单开票收款勾对（ReportsSaDispatch*.cs）：只用 ctx.Conn、账套号、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/dispatch_match", Any },
            // 销售订单准时交付（ReportsSaOtif*.cs）：同上。
            new string[] { "/u8co/v1/reports/sales_otif", Any },
            // 销售毛利分析（ReportsSalesMargin*.cs）：同上。
            new string[] { "/u8co/v1/reports/sales_margin", Any },
            // 收付款汇总、到期票据、现金流量统计（ReportsFin*.cs）：只用 ctx.Conn、账套号、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/receipts_payments", Any },
            new string[] { "/u8co/v1/reports/notes_due", Any },
            new string[] { "/u8co/v1/reports/cash_flow", Any },
            // 现金流量明细表、现金流量凭证查询（ReportsCashFlow*.cs）：同上。
            new string[] { "/u8co/v1/reports/cash_flow_detail", Any },
            new string[] { "/u8co/v1/reports/cash_flow_vouchers", Any },
            // 银行日记账、现金日记账、资金日报（ReportsCashier*.cs）：只用 ctx.Conn、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/bank_diary", Any },
            new string[] { "/u8co/v1/reports/cash_diary", Any },
            new string[] { "/u8co/v1/reports/funds_daily", Any },
            // 月末结账检查、存货核算检查、完工产品成本（ReportsAcct*.cs）：只用 ctx.Conn、账套号、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/close_check", Any },
            new string[] { "/u8co/v1/reports/ia_anomalies", Any },
            // 存货流水账、存货明细账、发出商品汇总表（ReportsIa*.cs）：同上。
            new string[] { "/u8co/v1/reports/ia_journal", Any },
            new string[] { "/u8co/v1/reports/ia_ledger", Any },
            new string[] { "/u8co/v1/reports/ia_en_summary", Any },
            new string[] { "/u8co/v1/reports/cost_unit", Any },
            new string[] { "/u8co/v1/reports/ca_inputs", Any },
            // 通用报表目录（UapCatalog）：只读 UFMeta / 账套库的元数据，只用 ctx.Conn 和权限快照。说明要用登录对象调 U8 字段权限组件、
            // 执行要跑报表组件，这两条留在写线程池。
            new string[] { UapReq.CatalogPath, Any },
            // 完工产品成本明细、在产品成本明细（ReportsCaDetail*.cs）：同上。
            new string[] { "/u8co/v1/reports/cost_finished", Any },
            new string[] { "/u8co/v1/reports/cost_wip", Any },
            // 期初余额（ReportsOpening*.cs）、凭证附件和单据附件列表（GlAttach、VoucherAttach）：只用 ctx.Conn 和权限快照。
            new string[] { "/u8co/v1/reports/opening_balance", Any },
            // 核销记录（ReportsArapWriteoff*.cs）：只用 ctx.Conn、登录账套和权限快照；能否取消用取消核销的闸门规则只读判断。
            new string[] { "/u8co/v1/reports/arap_writeoffs", Any },
            // 待制单清单、系统选项（ReportsArapPend*.cs、ReportsOptions.cs）：只用 ctx.Conn、登录日期和权限快照。
            new string[] { "/u8co/v1/reports/arap_pending_vouchers", Any },
            new string[] { "/u8co/v1/reports/options", Any },
            // 账套体检（ReportsReadiness*.cs）：只用 ctx.Conn、账套号、操作员编码和登录日期。
            new string[] { ReportsReadinessReq.Path, Any },
            new string[] { GlAttach.Path, Any },
            new string[] { VoucherAttach.Path, Any },
            // 按显示模板读取单据（VoucherView*.cs）：只用 ctx.Conn 和权限快照，不碰 ctx.Session。
            new string[] { VoucherView.Path, Any },
            // 显示模板结构（MetaView）：同上。
            new string[] { MetaView.Path, Any },
            // 名称解析（ArcResolve*.cs）：只用 ctx.Conn、登录日期和权限快照。
            new string[] { ArcResolve.Path, Any },
            // 幂等结果查询（IdemGet）：只读幂等记录，不碰 ctx.Session，也不查库。
            new string[] { IdemGet.Path, Any },
            // 幂等台账查询（IdemStatus）：只用 ctx.Conn（台账库三段名），不碰 ctx.Session。
            new string[] { IdemStatus.Path, Any },
            // 字段说明（MetaFields*.cs）：只用 ctx.Conn、操作员编码和 U8 目录下的 RsXml，不碰 ctx.Session。
            new string[] { MetaFieldsReq.Path, Any },
            // 单据画像（SaleParityProfile*.cs）：只用 ctx.Conn 的只读 SQL。
            new string[] { SaleParityProfileRoute.Path, Any },
            // 单据搜索（VoucherSearch*.cs，同 vouchers/list）、档案批量读取（ArcGetMany，同 archives/get）：只用 ctx.Conn 和权限快照。
            // 单据批量读取（LoadMany）不在这里登记：按类型与 vouchers/load 同一名单（Path 见 IsSqlRead）。
            new string[] { VoucherSearch.Path, Any },
            new string[] { SaleParityRoute.Path, Any },
            new string[] { ArcGetMany.Path, Any },
            // 单张票据读取（NotesRead）：只用 ctx.Conn 和权限快照，不登录 U8。
            new string[] { NotesReadReq.Path, Any },
            // 应收 / 应付处理记录与期间摘要（ArapProcList*.cs，事件源）：只用 ctx.Conn、登录日期和权限快照。
            new string[] { ArapProcListReq.Path, Any },
            // 权限快照、权限评估（PermSnapshot、PermEvaluate）：只用 ctx.Conn 和权限快照（PermLoad 的只读 SQL）。
            new string[] { PermSnapshot.Path, Any },
            new string[] { PermEvaluate.Path, Any },
            // 兼容性自检（CompatRoute）：库结构探测只用 ctx.Conn，服务器侧探测在自己的线程上，不碰 ctx.Session。
            new string[] { CompatRoute.CheckPath, Any }
        };

        public static bool IsSqlRead(WorkItem item)
        {
            if (item == null || item.Path == null)
            {
                return false;
            }
            string type = item.Type == null ? "" : item.Type.Name ?? "";
            // vouchers/load_many：逐张走 vouchers/load 的读取，线程池按 vouchers/load 的类型名单。
            string path = item.Path == LoadMany.Path ? LoadPath : item.Path;
            return Listed(path, type);
        }

        // 该类型的 vouchers/load 是纯 SQL 读取（load_many 的张数上限用它区分 SQL 与 COM 类型）。
        public static bool IsSqlLoad(VoucherKind kind)
        {
            return kind != null && Listed(LoadPath, kind.Name ?? "");
        }

        static bool Listed(string path, string type)
        {
            // 读 U8 视图的采购、库存单据（ViewRead 登记）。
            if (path == LoadPath && ViewRead.Has(type))
            {
                return true;
            }
            for (int i = 0; i < SqlReads.Length; i++)
            {
                string[] row = SqlReads[i];
                if (!string.Equals(row[0], path, StringComparison.Ordinal))
                {
                    continue;
                }
                if (row[1] == Any || string.Equals(row[1], type, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
