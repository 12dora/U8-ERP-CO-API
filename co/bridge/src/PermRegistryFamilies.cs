using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 按角色分族的只读报表（质量、生产、库龄、采购、销售、收付款与现金流、账务核对，ReportsFamilies）的权限规则。
    // 功能 id 取自 UFSystem 的 UA_Auth_base / UA_Auth_lang（UAP 报表授权其「_01」查询视图），数据权限对象与列同各报表的主表。
    // 同一单据口径的报表直接用同一份对象：产成品入库日报同产成品入库单、生产订单完工状况与用料分析同生产订单、
    // 销售订单执行统计同销售订单（ProductInObjs、ProductionOrderObjs、SaleOrderObjs，不抄列清单）。
    // 来料 / 产品、应收 / 应付各分两条规则，键带后缀（SplitKey，由请求体里的 kind / side 定）。
    // 存货金额另有一条遮蔽规则 mask:amount（MayViewAmount）：没有它的操作员照给数量，金额置空并标 masked_fields。
    internal static partial class PermRegistry
    {
        // 能看存货金额的功能 id（收发存汇总、库龄的金额列用，规则 mask:amount）。
        internal const string AmountAuth = "IA3011_01";
        internal const string AmountRule = "mask:amount";

        // 按请求体字段分两条规则的报表：{ 报表名, 字段, 取该值时的后缀, 其余（含没带字段）时的后缀 }。
        // 往来报表按 side 分应收 / 应付，质量统计按 kind 分来料 / 产品，收付款汇总与到期票据按 side。
        static readonly string[][] Splits = new string[][]
        {
            new string[] { "arap_balance", "side", "ap", "ar" },
            new string[] { "arap_aging", "side", "ap", "ar" },
            new string[] { "arap_detail", "side", "ap", "ar" },
            new string[] { "receipts_payments", "side", "ap", "ar" },
            new string[] { "notes_due", "side", "ap", "ar" },
            new string[] { "qm_indicators", "kind", "product", "incoming" },
            new string[] { "qm_pass_rate", "kind", "product", "incoming" }
        };

        static string[] SplitRow(string name)
        {
            for (int i = 0; i < Splits.Length; i++)
            {
                if (Splits[i][0] == name)
                {
                    return Splits[i];
                }
            }
            return null;
        }

        // 分两条规则的报表的规则键 report:<name>:<后缀>；不是这些报表返回 null。
        static string SplitKey(string name, WorkItem item)
        {
            string[] row = SplitRow(name);
            if (row == null)
            {
                return null;
            }
            return "report:" + name + ":" + (BodyText(item, row[1]) == row[2] ? row[2] : row[3]);
        }

        // 一张报表可能的规则后缀（自检用）：登记在 Splits 里的取其两个值，其余按应收 / 应付（核销记录、期初余额等）。
        internal static string[] KeySuffixes(string name)
        {
            // 价格历史按来源单据分三条。
            if (name == ReportsPuReq.PriceHistory)
            {
                return ReportsPuListReq.Sources;
            }
            // 待检队列按种类和阶段分六条。
            if (name == ReportsPuReq.Inspection)
            {
                return ReportsPuListReq.Queues();
            }
            string[] row = SplitRow(name);
            return row == null ? new string[] { "ar", "ap" } : new string[] { row[3], row[2] };
        }

        // 该操作员能否看存货金额：账套主管，或持有 IA3011_01（mask:amount）。库存汇总、库龄在组装响应前问一次。
        internal static bool MayViewAmount(WorkContext ctx)
        {
            PermRule rule = ForKey(AmountRule);
            return rule != null && PermCheck.Of(ctx).HasAny(rule.Auths);
        }

        // 金额被遮时在响应体里标 masked_fields: ["amount"]（与已有的字段名并集、排序去重）；金额字段本身由调用方置 null。
        internal static void NoteAmountMasked(Dictionary<string, object> body)
        {
            List<string> names = new List<string>();
            object old;
            if (body.TryGetValue(PermMask.Key, out old))
            {
                IEnumerable list = old as IEnumerable;
                if (list != null)
                {
                    foreach (object one in list)
                    {
                        names.Add(Convert.ToString(one));
                    }
                }
            }
            if (!names.Contains("amount"))
            {
                names.Add("amount");
            }
            names.Sort(StringComparer.Ordinal);
            body[PermMask.Key] = names;
        }

        // 产成品入库单的数据权限对象（与 voucher:product_in 同一份 Rd()）：产成品入库日报共用。
        static PermObj[] ProductInObjs()
        {
            return Rd("product_in", "产成品入库单", ProductInAuth, "rdrecords10", false, false).Objs;
        }

        static PermRule[] FamilyReportRules()
        {
            return JoinRules(MaskRules(), QmReportRules(), MfgStockReportRules(), PuListRules(), PendingRules(), PuSaReportRules(),
                FinAcctReportRules(), CashierReportRules(), IaReportRules());
        }

        static PermRule[] JoinRules(params PermRule[][] parts)
        {
            List<PermRule> all = new List<PermRule>();
            for (int i = 0; i < parts.Length; i++)
            {
                all.AddRange(parts[i]);
            }
            return all.ToArray();
        }

        // 字段遮蔽用的规则：只有功能 id，没有路由。
        static PermRule[] MaskRules()
        {
            return new PermRule[] { R(AmountRule, "存货金额", A(AmountAuth)) };
        }

        static PermRule[] QmReportRules()
        {
            const string m = PermModuleOptions.QM;
            return new PermRule[]
            {
                RM(m, "report:qm_indicators:incoming", "来料指标检验统计表", A("QM040125_01"),
                    PermObj.Opt(PermObj.Vendor, "CVENCODE"), PermObj.H(PermObj.Inventory, "CINVCODE")),
                RM(m, "report:qm_indicators:product", "产品指标检验统计表", A("QM040329_01"), PermObj.H(PermObj.Inventory, "CINVCODE")),
                RM(m, "report:qm_pass_rate:incoming", "来料检验统计分析表", A("QM040101_01"),
                    PermObj.Opt(PermObj.Vendor, "CVENCODE"), PermObj.H(PermObj.Inventory, "CINVCODE")),
                RM(m, "report:qm_pass_rate:product", "产品检验统计分析表", A("QM040301_01"), PermObj.H(PermObj.Inventory, "CINVCODE"))
            };
        }

        // 生产三张（产成品入库日报、生产订单完工状况、生产订单用料）和库龄分析。
        static PermRule[] MfgStockReportRules()
        {
            return new PermRule[]
            {
                RM(PermModuleOptions.ST, "report:production_daily", "产成品入库日报", A(ProductInAuth), ProductInObjs()),
                RM(PermModuleOptions.MO, "report:mo_progress", "生产订单完工状况表", A("MO04005_01"), ProductionOrderObjs()),
                RM(PermModuleOptions.MO, "report:mo_consumption", "生产订单用料分析", A("MO04005_01", "MO03005Q"), ProductionOrderObjs()),
                RM(PermModuleOptions.MO, "report:mo_lines", "生产订单明细表", A("MO04002_01"), ProductionOrderObjs()),
                RM(PermModuleOptions.MO, "report:mo_allocations", "生产订单子件明细", A("MO04002_01", "MO03005Q"), ProductionOrderObjs()),
                RM(PermModuleOptions.BO, "report:material_check", "物料清单查询", A("BO01001Q"),
                    PermObj.H(PermObj.Inventory, "InvCode")),
                RM(PermModuleOptions.ST, "report:stock_age", "库龄分析", A("ST020205_01", "ST020204_01"),
                    PermObj.H(PermObj.Warehouse, "cWhCode"), PermObj.H(PermObj.Inventory, "cInvCode")),
                // 库存展望：「库存展望查询」ST020303_01（U8 授权目录 UA_Auth）。
                // 采购订单、销售订单行没有仓库，这部分预计收发的仓库为空，按可空处理。
                RM(PermModuleOptions.ST, ReportsStockForecastReq.RuleKey, "库存展望", A("ST020303_01"),
                    PermObj.Opt(PermObj.Warehouse, "cWhCode"), PermObj.H(PermObj.Inventory, "cInvCode"))
            };
        }

        // 价格历史（按来源单据的查询 id）、未开票入库、采购入库日报。供应商、存货对象与列同采购综合统计；入库行的仓库
        // 沿用采购入库单查询规则（库存管理的仓库权限选项，采购管理没有）。
        static PermRule[] PuListRules()
        {
            const string m = PermModuleOptions.PU;
            PermObj vendor = PermObj.Opt(PermObj.Vendor, "cVenCode");
            PermObj inv = PermObj.H(PermObj.Inventory, "cInvCode");
            PermObj wh = ObjOf(RuleIn(StRules(), "voucher:purchase_in"), PermObj.Warehouse);
            const string history = "report:" + ReportsPuReq.PriceHistory + ":";
            return new PermRule[]
            {
                RM(m, history + "order", "采购订单价格历史", A("PU0301", "PU0310"), vendor, inv),
                RM(m, history + "receipt", "采购入库价格历史", A("ASM0101"), vendor, inv, wh),
                RM(m, history + "invoice", "采购发票价格历史", A("PU04300108", "PU04300208"), vendor, inv),
                RM(m, "report:unbilled_receipts", "未开票采购入库", A("PU040305", "PU050307_01"), vendor, inv, wh),
                RM(m, "report:purchase_receipts_daily", "采购入库日报", A("PU050307_01"), vendor, inv, wh)
            };
        }

        // 待检队列每个种类、阶段一条：功能权限和记录权限同所列单据的查询规则。待报检、待检验按报检单，待入库按检验单。
        static PermRule[] PendingRules()
        {
            PermRule[] vouchers = MoQmRules();
            string[] queues = ReportsPuListReq.Queues();
            PermRule[] rules = new PermRule[queues.Length];
            for (int i = 0; i < queues.Length; i++)
            {
                string[] q = queues[i].Split(':');
                string type = "qm_" + q[0] + (q[1] == "receipt" ? "_check" : "_inspect");
                PermRule voucher = RuleIn(vouchers, "voucher:" + type);
                rules[i] = RM(voucher.Module, "report:" + ReportsPuReq.Inspection + ":" + queues[i],
                    q[0] == "product" ? "产品待检队列" : "来料待检队列", voucher.Auths, RowsOf(voucher));
            }
            return rules;
        }

        static PermRule RuleIn(PermRule[] rules, string key)
        {
            return Array.Find(rules, delegate(PermRule r) { return r.Key == key; });
        }

        static PermObj ObjOf(PermRule rule, string obj)
        {
            return Array.Find(rule.Objs, delegate(PermObj o) { return o.Obj == obj; });
        }

        static PermObj[] RowsOf(PermRule rule)
        {
            return Array.ConvertAll(rule.Objs, delegate(PermObj o) { return o.AsRow(); });
        }

        // 采购两张和销售五张。
        static PermRule[] PuSaReportRules()
        {
            return new PermRule[]
            {
                RM(PermModuleOptions.PU, "report:purchase_analysis", "采购综合统计表", A("PU050307_01"),
                    PermObj.Opt(PermObj.Vendor, "cVenCode"), PermObj.H(PermObj.Inventory, "cInvCode")),
                RM(PermModuleOptions.PU, "report:arrival_otif", "采购时效性统计表", A("PU050314_01"),
                    PermObj.H(PermObj.Vendor, "cVenCode"), PermObj.H(PermObj.Inventory, "cInvCode")),
                RM(PermModuleOptions.SA, "report:open_orders", "销售订单执行统计表", A("SA030105_01"), SaleOrderObjs()),
                RM(PermModuleOptions.SA, "report:dispatch_match", "发货单开票收款勾对表", A("SA040405_01"), DispatchObjs()),
                RM(PermModuleOptions.SA, "report:sales_price_history", "单据历史价格查询", A("SA031209", "SA040401_01"),
                    PermObj.H(PermObj.Customer, "cCusCode"), PermObj.H(PermObj.Inventory, "cInvCode")),
                RM(PermModuleOptions.SA, "report:customer_churn", "销售统计表", A("SA040401_01"),
                    PermObj.H(PermObj.Customer, "cCusCode"), PermObj.Opt(PermObj.Person, "cPersonCode")),
                // 销售毛利分析：数据来自销售发票（收入）和销售出库单、存货核算（成本）。功能 id「查询销售毛利分析」SA040504_01（U8 授权目录 UA_Auth），
                // 并收销售发票查询、列表 id（同经营管理销售分析）。
                // 数据权限挂在发票行（CTE q）的同名列上：客户、存货必控，业务员、部门可空。
                RM(PermModuleOptions.SA, ReportsSalesMarginReq.RuleKey, "销售毛利分析",
                    A("SA040504_01", "SA03030201", "SA03030301", "SA03030202", "SA03030302", "SA03030101"),
                    PermObj.H(PermObj.Customer, "cCusCode"), PermObj.H(PermObj.Inventory, "cInvCode"),
                    PermObj.Opt(PermObj.Person, "cPersonCode"), PermObj.Opt(PermObj.Department, "cDepCode")),
                // 准时交付按订单行统计，对象同销售订单，都加在明细行（CTE l 的同名列）上。
                RM(PermModuleOptions.SA, "report:sales_otif", "销售订单执行统计表", A("SA030105_01"),
                    PermObj.H(PermObj.Customer, "cCusCode"), PermObj.H(PermObj.Department, "cDepCode"),
                    PermObj.H(PermObj.Person, "cPersonCode"), PermObj.H(PermObj.SaleType, "cSTCode"),
                    PermObj.H(PermObj.Inventory, "cInvCode"))
            };
        }

        // 收付款与现金流三张（收付款、到期票据按应收 / 应付各一条）和账务核对三张。
        static PermRule[] FinAcctReportRules()
        {
            return new PermRule[]
            {
                RM(PermModuleOptions.AR, "report:receipts_payments:ar", "收款单查询", A("AR0601031"), PermObj.H(PermObj.Customer, "cDwCode"),
                    PermObj.Opt(PermObj.Department, "cDeptCode"), PermObj.Opt(PermObj.Person, "cPerson")),
                RM(PermModuleOptions.AP, "report:receipts_payments:ap", "付款单查询", A("AP0601031"), PermObj.H(PermObj.Vendor, "cDwCode"),
                    PermObj.Opt(PermObj.Department, "cDeptCode"), PermObj.Opt(PermObj.Person, "cPerson")),
                RM(PermModuleOptions.AR, "report:notes_due:ar", "应收票据到期分析", A("AR212013", "AR2231"), PermObj.Opt(PermObj.Customer, "cDwCode")),
                RM(PermModuleOptions.AP, "report:notes_due:ap", "应付票据到期分析", A("AP212013", "AP2231"), PermObj.Opt(PermObj.Vendor, "cDwCode")),
                R("report:cash_flow", "现金流量统计表", A("GL1302", "GL1301")),
                // 分录科目的数据权限只在总账选项 bQryCtlSubj 打开时生效（同 gl_detail）。
                RM(PermModuleOptions.GL, "report:cash_flow_detail", "现金流量明细表", A("GL1301"), PermObj.H(PermObj.Account, "ccode")),
                RM(PermModuleOptions.GL, "report:cash_flow_vouchers", "现金流量凭证查询", A("GL0214"), PermObj.H(PermObj.Account, "ccode")),
                R("report:close_check", "月末结账检查", CloseStatusAuths()),
                RM(PermModuleOptions.IA, "report:ia_anomalies", "存货核算检查", A("IA3017_01", AmountAuth),
                    PermObj.Opt(PermObj.Vendor, "cVenCode"), PermObj.H(PermObj.Inventory, "cInvCode"),
                    PermObj.Opt(PermObj.Warehouse, "cWhCode")),
                RM(PermModuleOptions.CA, "report:cost_unit", "完工产品成本汇总表", A("CA0504_01", "CA0512"), PermObj.H(PermObj.Inventory, "InvCode")),
                RM(PermModuleOptions.CA, "report:cost_finished", "完工产品成本明细表", A("CA0512_01"), PermObj.H(PermObj.Inventory, "InvCode")),
                RM(PermModuleOptions.CA, "report:cost_wip", "在产品成本明细表", A("CA0513_01"), PermObj.H(PermObj.Inventory, "InvCode")),
                // 成本核算期间数据：路由规则只要求能读其中一张表（各表功能 id 的并集），逐张表的功能权限在 ReportsCaInputs.Permit 里查，
                // 数据权限按成本核算对象的存货（解析不到存货的行不过滤）。
                RM(PermModuleOptions.CA, "report:ca_inputs", "成本核算期间数据", ReportsCaInputsDef.AllAuths(), PermObj.Opt(PermObj.Inventory, "InvCode"))
            };
        }
    }
}
