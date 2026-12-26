using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 字段权限：桥的单据类型 / 报表段 → U8 字段权限对象（AA_ColumnAuth.cKey，即 iAuthType=1 的 cBusObId），
    // 以及字段名的规范化、金额组与别名。PermMask 按这里的范围遮字段。只有常量和纯函数。
    // 范围的 Keys 为 null 表示「类型没有登记对象」：从严，用操作员全部对象的拒绝字段逐个按名字比对（不展开金额组）。
    internal sealed class ColScope
    {
        // 只遮响应体里的这一段（如 purchases）；空串表示整个响应体。
        public string Section;
        public string[] Keys;
        // 报表自己的字段权限对象（Keys 的子集）：这些对象上的任何拒绝都按金额组处理，见 PermMask.RuleOf。
        public string[] Strict = new string[0];
        // 物理列 → 响应别名（{列, 别名}）：物理列被拒绝时别名一并置空。例：按账套配置的数电号列；生产订单子件替代料的
        // inv_code、define22…（MoSubs.MaskAliases）。
        public readonly List<string[]> Aliases = new List<string[]>();

        // Section 是一行一张单据的数组（追溯的节点）：每行按自己 type 的单据类型遮（PermColumnKeys.Row），不看 Keys。
        public bool ByType;

        // 响应里的 expected、actual 是同一对象 column 所指物理列的值（一致性校验的违规项）：该列看不见时一并置空。
        public bool ColumnValues;

        public ColScope(string section, string[] keys)
        {
            Section = section ?? "";
            Keys = keys;
        }

        public ColScope(string section, string[] keys, string[] strict)
            : this(section, keys)
        {
            Strict = strict ?? new string[0];
        }

        public void Alias(string column, string alias)
        {
            Aliases.Add(new string[] { column, alias });
        }

        // Strict 里有对象被拒绝了任何字段。
        public bool StrictDenied(PermContext p)
        {
            for (int i = 0; i < Strict.Length; i++)
            {
                if (p.DeniedFields(Strict[i]).Count > 0)
                {
                    return true;
                }
            }
            return false;
        }
    }

    internal static class PermColumnMap
    {
        internal static readonly string[] PurchaseIn = new string[] { "24", "pu[__]入库明细表", "puordergeneralqueryrkd" };
        static readonly string[] Arrival = new string[] { "26" };
        static readonly string[] Order = new string[] { "88" };
        internal static readonly string[] SaleOut = new string[] { "0303" };
        static readonly string[] DispatchKeys = new string[] { "01", "VCH_01", "dispatchpriceref", "SARefDispB" };
        // 期初结存、存货核算的金额没有自己的字段权限对象：从严取出入库单列表的并集。
        internal static readonly string[] RdUnion = new string[] { "24", "0301", "0302", "0303", "0411", "0412" };
        // U8 没有字段权限对象的单据（总账、应收单 / 应付单、票据）：不遮，也不按名字比对（金额别名在这些模块里另有含义）。
        // 收款单、付款单有对象（见 TypeKeys 的 ar_receipt 等）。
        static readonly string[] NoObject = new string[0];

        static readonly Dictionary<string, string[]> TypeKeys = BuildTypes();

        // 金额组：活动对象上任一成员被拒绝时，响应里出现的全部成员一起置空（从严，防止从同行的其他金额反推）。数量不在组里。
        static readonly HashSet<string> Money = Set(
            "iUnitCost", "iPrice", "iAPrice", "iPUnitCost", "iPPrice", "iOriCost", "iOriTaxCost", "iOriMoney", "iOriSum",
            "iOriTaxPrice", "iTaxPrice", "iSum", "iMoney", "iTax", "iCost", "iDisCount", "iUnitPrice", "iTaxUnitPrice",
            "iQuotedPrice", "iNatUnitPrice", "iNatMoney", "iNatTax", "iNatSum", "iNatDisCount", "iOrderAmt", "iOrderAmt_f",
            "fSaleCost", "fSalePrice", "iTVACost", "iTVAPrice", "iTVPCost", "iTVPPrice", "iAVACost", "iAVAPrice",
            "iAVPCost", "iAVPPrice", "iArrMoney", "iArrNatMoney", "iInvMoney", "iOriTotal", "iTotal", "iFHMoney",
            "iKPMoney", "iExchSum", "iMoneySum", "iAOutPrice", "iAInPrice", "iProcessCost", "iProcessFee", "iMaterialFee",
            "iSettleCost", "iNatInvMoney", "iOriInvMoney", "iClaim", "fcusminprice", "iAmount", "iAmount_f",
            // 收付款单及退款：本币、原币、余额、不计汇率金额。
            "iRAmount", "iRAmount_f", "iAmt", "iAmt_f", "iRAmt", "iRAmt_f", "iNotRateAmount", "iNotRateAmount_f", "ifaresettled_f",
            // 采购单据、调价单。
            "fUnitPrice", "fTaxPrice", "fMoney", "fconmoney", "fconorimoney", "iBargain", "iReceivedMoney", "iNatArrMoney",
            "iInvMPCost", "inattaxprice", "iExMoney", "iNLostMoney", "mNLostTax", "fretmoney", "iZbjMoney", "iOriZbjMoney",
            "iNoRateZbjMoney", "iOriNoRateZbjMoney", "ijustprice", "ijusttaxprice", "iSVACost", "iSVAPrice", "iSVCost",
            "iSVPrice", "iSVExpense", "fexcise", "fimostfee", "ProcessFee", "MaterialFee",
            // 销售单据。
            "iSettlePrice", "iSettleNum", "icostsum", "dblPreExchMomey", "dblPreMomey", "fappretwkpsum", "fappretykpsum", "fEnSettleSum",
            "fLastSettleSum", "fretsum", "fretsumykp", "fsumpaymoney", "fVeriBillSum", "fVeriRetSum", "fVeriDispSum",
            "fPurBillSum", "fPurSum", "fbooksum", "fbooknatsum", "fgbooksum", "fgbooknatsum", "fpasum", "ftaxpasum",
            "fnatpasum", "fnattaxpasum", "fretailapportionamount", "fretailrealamount", "fretailsettleamount",
            // 库存单据、盘点、出入库调整。
            "fACost", "impcost", "isTax", "iShareMaterialFee", "iSMaterialFee", "iSProcessFee", "iJhdj", "iJhJe", "iSjDJ",
            "iSjJe", "iJVPrice", "ijvpricedif", "fInvPriceDif", "fLbrPriceDif", "fManuFixPriceDif", "fManuVarPriceDif",
            "fOmCostDif");

        // 桥自己起的金额别名（列表、报表的汇总列）。只在有字段权限对象的范围里起作用。
        static readonly HashSet<string> Alias = Set(
            "amount", "amt", "nat_amount", "amount_tax_incl", "total_amount", "total_amount_tax_incl", "cogs", "gross",
            "gross_pct", "in_price", "price", "unit_price", "unit_cost", "cost", "amount_tax", "unit_price_tax", "est_amount",
            "open_amount", "refund_amount", "net_amount", "revenue_current", "revenue_baseline", "settled", "costed_amount",
            "uncosted_amount", "open_receipt", "amount_fc");

        // 报表对象的中文列名 → 物理列名（如 pu[__]入库明细表）。没有对上的中文名不起作用（响应里没有这个键）。
        static readonly Dictionary<string, string> Titles = BuildTitles();

        static Dictionary<string, string[]> BuildTypes()
        {
            Dictionary<string, string[]> map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            map["purchase_in"] = PurchaseIn;
            map["arrival"] = Arrival;
            map["purchase_return"] = Arrival;
            map["arrival_reject"] = Arrival;
            map["purchase_order"] = Order;
            map["purchase_requisition"] = Order;
            // 供应商存货调价单（卡片 pu03）。
            map[PuPriceReq.KindName] = new string[] { PuPrice.Card };
            map["other_in"] = new string[] { "0301" };
            map["other_out"] = new string[] { "0302" };
            map["sale_out"] = SaleOut;
            map["transfer"] = new string[] { "0304" };
            map["transfer_request"] = new string[] { "0304" };
            map["shape_change"] = new string[] { "0305" };
            map["assembly"] = new string[] { "0308" };
            map["disassembly"] = new string[] { "0309" };
            map[StockScrap.RecordName] = new string[] { "0314" };
            map[StockScrap.DisposalName] = new string[] { "0315" };
            map[StockLimit.KindName] = new string[] { StockLimit.Card };
            map["product_in"] = new string[] { "0411" };
            map["material_out"] = new string[] { "0412" };
            map[MaterialApp.KindName] = new string[] { MaterialApp.Card };
            map["sale_order"] = PermColumnReports.SaleOrder;
            map["sale_invoice"] = PermColumnReports.SaleInvoice;
            map["purchase_invoice"] = PermColumnReports.PuInvoice;
            map["dispatch"] = DispatchKeys;
            map["sale_return"] = DispatchKeys;
            map["sale_return_apply"] = DispatchKeys;
            // 销售报价单：账套库 AA_BusObject_base（iAuthType=1）的「销售报价单」VCH_16、「销售报价单列表」16、「参照报价单」。
            map[SaleQuoteRead.KindName] = new string[] { "16", "VCH_16", "quotepriceref" };
            map["purchase_settle"] = PurchaseIn;
            map["stock_opening"] = RdUnion;
            map["stock_check"] = RdUnion;
            map["ia_adjust"] = RdUnion;
            map["inventory_price_adjust"] = RdUnion;
            // 物料清单：U8 的「物料清单资料查询」对象（BO26，生产制造 BO）。
            map[BomRoutes.KindName] = new string[] { "BO26" };
            // 收款单、付款单和它们的退款：U8 的收款单 / 付款单对象 VCH_AR48 / VCH_AR49 / VCH_AP48 / VCH_AP49（收付款汇总用同一份）。
            map["ar_receipt"] = PermColumnReports.Receipts;
            map["ar_refund"] = PermColumnReports.Receipts;
            map["ap_payment"] = PermColumnReports.Payments;
            map["ap_refund"] = PermColumnReports.Payments;
            string[] none = new string[]
            {
                "ar_bill", "ap_bill", "ar_note", "ap_note"
            };
            for (int i = 0; i < none.Length; i++)
            {
                map[none[i]] = NoObject;
            }
            return map;
        }

        static Dictionary<string, string> BuildTitles()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            map["原币无税金额"] = "iOriMoney";
            map["原币价税合计"] = "iOriSum";
            map["原币税额"] = "iOriTaxPrice";
            map["原币含税单价"] = "iOriTaxCost";
            map["原币无税单价"] = "iOriCost";
            map["本币价税合计"] = "iSum";
            map["本币税额"] = "iTaxPrice";
            map["本币无税金额"] = "iMoney";
            map["本币无税单价"] = "iUnitCost";
            return map;
        }

        static HashSet<string> Set(params string[] names)
        {
            return new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        }

        // 单据类型 → 对象；没有登记返回 null（调用方从严按全部对象比对）。
        internal static string[] KeysOfType(string type)
        {
            string[] keys;
            if (type != null && TypeKeys.TryGetValue(type.Trim(), out keys))
            {
                return keys;
            }
            return null;
        }

        // 字段名规范化：去空格；带「B;」「T;」这类前缀时取最后一个分号之后；中文列名换成物理列名。比较一律不分大小写。
        internal static string Normalize(string fld)
        {
            string text = fld == null ? "" : fld.Trim();
            int cut = text.LastIndexOf(';');
            if (cut >= 0)
            {
                text = text.Substring(cut + 1).Trim();
            }
            string mapped;
            return Titles.TryGetValue(text, out mapped) ? mapped : text;
        }

        // 表头自定义项物理列 → 搜索响应键：cDefine10 → define10。Titles 若把栏目标题映到 cDefineN，Normalize 之后同样对得上。
        internal static string DefineAlias(string column)
        {
            string name = Normalize(column);
            const string prefix = "cDefine";
            int n;
            if (name.Length <= prefix.Length
                || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(name.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out n)
                || n < 1 || n > 16)
            {
                return null;
            }
            return "define" + n.ToString(CultureInfo.InvariantCulture);
        }

        // 操作员是否被拒绝该物理列：按类型的字段权限对象（KeysOfType）比对 Normalize 后的名字。
        // 没有登记对象（空数组，如应收单）不遮；未登记类型（null）从严按全部对象的拒绝字段比对。
        internal static bool FieldDenied(PermContext p, string type, string column)
        {
            if (p == null || p.Supervisor || p.Columns.Count == 0 || string.IsNullOrEmpty(column))
            {
                return false;
            }
            string want = Normalize(column);
            if (want.Length == 0)
            {
                return false;
            }
            string[] keys = KeysOfType(type);
            if (keys != null && keys.Length == 0)
            {
                return false;
            }
            return keys == null ? DeniedAny(p, want) : DeniedOn(p, keys, want);
        }

        static bool DeniedOn(PermContext p, string[] keys, string want)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (DeniedSet(p.DeniedFields(keys[i]), want))
                {
                    return true;
                }
            }
            return false;
        }

        static bool DeniedAny(PermContext p, string want)
        {
            foreach (HashSet<string> set in p.Columns.Values)
            {
                if (DeniedSet(set, want))
                {
                    return true;
                }
            }
            return false;
        }

        static bool DeniedSet(HashSet<string> set, string want)
        {
            foreach (string fld in set)
            {
                if (string.Equals(Normalize(fld), want, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool IsMoney(string name)
        {
            return name != null && Money.Contains(name);
        }

        // 金额组成员或金额别名（含 *_amount，如 shipped_amount、paid_nat_amount；*_amt，如收发存汇总的 closing_amt）。
        internal static bool IsMoneyKey(string name)
        {
            if (name == null)
            {
                return false;
            }
            return Money.Contains(name) || Alias.Contains(name) || name.EndsWith("_amount", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("_amt", StringComparison.OrdinalIgnoreCase);
        }

        // 一个请求要遮的范围；空表示不遮（总账、档案、没有金额列的报表等）。vouchers/view 自己按 vouchers/load 的范围
        // 去掉被拒绝的字段（VoucherView.Mask），出口不再遮：响应的结构键（name、label、value 等）不能被当成列名置空。
        internal static List<ColScope> Plan(WorkItem item)
        {
            List<ColScope> plan = new List<ColScope>();
            string path = item == null || item.Path == null ? "" : item.Path;
            if (Unmasked(path))
            {
                return plan;
            }
            if (path.StartsWith(Requests.ReportRoot, StringComparison.Ordinal))
            {
                ReportPlan(item, path.Substring(Requests.ReportRoot.Length), plan);
                return plan;
            }
            string type = TypeOf(item);
            if (type.Length > 0)
            {
                plan.Add(ScopeOfType(item, type));
            }
            return plan;
        }

        // 出口不遮的路由：perm/snapshot 等、总账、档案、vouchers/view 与 meta/view（自己遮）。
        static bool Unmasked(string path)
        {
            return path.Length == 0 || path == VoucherView.Path || path == MetaView.Path || PermSnapshot.Owns(path)
                || path.StartsWith(Requests.GlRoot, StringComparison.Ordinal)
                || path.StartsWith(Requests.ArcRoot, StringComparison.Ordinal);
        }

        // 报表：分族报表见 PermColumnReports；订单执行按订单类型；追溯的每个节点是一张单据，按自己的单据类型；销售分析的成本按销售出库；资金存货只遮采购段与存货段；期初只遮库存期初。
        static void ReportPlan(WorkItem item, string name, List<ColScope> plan)
        {
            // 分族报表（销售、采购、收付款、库存金额）：范围见 PermColumnReports。
            ColScope scope = PermColumnReports.ScopeOf(item, name);
            if (scope != null)
            {
                plan.Add(scope);
            }
            else if (name == ReportsTraceReq.TraceName)
            {
                scope = new ColScope("nodes", NoObject);
                scope.ByType = true;
                plan.Add(scope);
            }
            else if (name == ReportsTraceReq.ExecName)
            {
                plan.Add(new ColScope("", KeysOfType(BodyText(item, "type"))));
            }
            else if (name == ReportsMgmtSalesReq.Name)
            {
                plan.Add(new ColScope("", SaleOut));
            }
            else if (name == ReportsMgmtGlReq.CashName)
            {
                plan.Add(new ColScope("purchases", PurchaseIn));
                plan.Add(new ColScope("inventory", RdUnion));
            }
            else if (name == ReportsOpeningReq.Name && BodyText(item, "module") == "stock")
            {
                plan.Add(new ColScope("", RdUnion));
            }
        }

        // 库存单据读取里货位的响应键：{物理列, 响应键}。positions[] 是 cposcode，serials[] 是 position / in_position
        // （调拨单分调出、调入货位）。
        // 调拨单的 positions[] 是调出货位的台账记录，数量、件数、批号对应行上的 iTVQuantity、iTVNum、cTVBatch。
        static readonly string[][] PositionKeys = new string[][]
        {
            new string[] { "cPosition", "cposcode" }, new string[] { "cPosition", "position" },
            new string[] { "cPosCode", "position" }, new string[] { "cOutPosCode", "position" },
            new string[] { "cOutPosition", "position" }, new string[] { "cInPosCode", "in_position" },
            new string[] { "cInPosition", "in_position" }, new string[] { "cOutPosCode", "cposcode" },
            new string[] { "iTVQuantity", "iquantity" }, new string[] { "iTVNum", "inum" }, new string[] { "cTVBatch", "cbatch" }
        };

        static void BindPosition(ColScope scope, string type)
        {
            VoucherKind kind = Kinds.Find(type);
            if (kind == null || kind.Family != "st")
            {
                return;
            }
            for (int i = 0; i < PositionKeys.Length; i++)
            {
                scope.Alias(PositionKeys[i][0], PositionKeys[i][1]);
            }
        }

        // 响应里有列表键名的路由。
        static readonly string[] ListKeyed = new string[]
        {
            Requests.ListPath, VoucherSearch.Path, LoadMany.Path, PermRead.LoadPath, SaleParityRoute.Path
        };

        // 发票读取的 state 里应收、应付审核的键（ArapAuditSql.StateOf）：{ 单据类型, 审核人列, 审核日期列 }，列同 ArapAuditSql 的 StateSql。
        internal static readonly string[][] ArapAuditColumns = new string[][]
        {
            new string[] { "sale_invoice", "cVerifier", "dArverifydate" },
            new string[] { "purchase_invoice", "cPBVVerifier", "dverifydate" }
        };

        static void BindArapAudit(ColScope scope, string type)
        {
            foreach (string[] row in ArapAuditColumns)
            {
                if (row[0] == type)
                {
                    scope.Alias(row[1], "arap_verifier");
                    scope.Alias(row[2], "arap_verified_at");
                }
            }
        }

        static ColScope ScopeOfType(WorkItem item, string type)
        {
            ColScope scope = new ColScope("", KeysOfType(type));
            BindTax(scope, item, type);
            BindPosition(scope, type);
            BindArapAudit(scope, type);
            scope.ColumnValues = item.Path == SaleParityRoute.Path;
            // 读取：表头、表体是物理列名，顶层 code 和 state 的审核人、审核日期是通用键名，与列表同一份对应。
            if (Array.IndexOf(ListKeyed, item.Path) >= 0)
            {
                PermColumnKeys.List(scope, type);
            }
            if (type == "production_order" || type == BomRoutes.KindName)
            {
                // 生产订单子件、物料清单子件行的替代料用通用键名（形状同 SubstituteRows），按对应的子件列遮（MoSubs.MaskAliases）：
                // 存货 InvCode → inv_code、Free1–10 → free1…（物料清单行的子件同名，一并遮），Define22–37 → define22…。
                for (int i = 0; i < MoSubs.MaskAliases.Length; i++)
                {
                    scope.Alias(MoSubs.MaskAliases[i][0], MoSubs.MaskAliases[i][1]);
                }
            }
            BindMerge(scope, type);
            return scope;
        }

        // 来料、产品检验单的合并明细 merge_sources 用通用键名，按对应的检验单列遮（QmMergeRead.MaskAliases）。
        static void BindMerge(ColScope scope, string type)
        {
            QmSpec spec = QmSpec.Find(type);
            for (int i = 0; spec != null && !spec.Inspect && i < QmMergeRead.MaskAliases.Length; i++)
            {
                scope.Alias(QmMergeRead.MaskAliases[i][0], QmMergeRead.MaskAliases[i][1]);
            }
        }

        static void BindTax(ColScope scope, WorkItem item, string type)
        {
            if (type != TaxInvoiceNo.KindName)
            {
                return;
            }
            string col = TaxInvoiceNo.FieldOf(item);
            if (col == null)
            {
                return;
            }
            scope.Alias(col, TaxInvoiceNo.Alias);
        }

        static string TypeOf(WorkItem item)
        {
            if (item.Type != null)
            {
                return item.Type.Name ?? "";
            }
            return BodyText(item, "type");
        }

        internal static string BodyText(WorkItem item, string key)
        {
            if (item == null || item.Body == null)
            {
                return "";
            }
            string text = Requests.Field(item.Body, key) as string;
            return text == null ? "" : text.Trim();
        }
    }
}
