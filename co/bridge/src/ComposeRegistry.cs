using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 组合写入登记表的一条规则（纯数据，区分准入与明确排除，各附一条简明中文理由）。
    internal sealed class ComposeEntry
    {
        public string Route;
        public string[] Types;
        public string[] Ops;
        public bool Admitted;
        // 特殊条件标记："" 无条件；"gl_sql" 仅 glStateViaService=false；"dry_run" 只在预演组合里准入；
        // "sale_out_no_lines" 只是对外声明，不影响校验：按行生成销售出库也准入，另以 with_lines: true 公开；保留旧值，
        // 让只认 when 的调用方维持原来的分步写法。
        // "eai_archive" 排除非受控 SQL 的 EAI 档案。
        public string Condition;
        public string Reason;
    }

    // 组合写入准入 / 排除清单的唯一属主。同时驱动请求校验（400 not_composable）和 meta.features.compose。
    internal static class ComposeRegistry
    {
        public const string NotComposableCode = "not_composable";
        const string RoutePrefix = "/u8co/v1/";
        const string GlServiceReason = "总账凭证状态操作在 glStateViaService=true 时经 U8 应用服务自行提交，不能参与组合事务";
        const string SaleOutLines = "sale_out_no_lines";
        const string EaiArchiveReason = "该档案写入走 EAI 自行提交，不能共享事务";

        static readonly string[] CreateTypes = new string[]
        {
            "sale_order", "dispatch", "sale_invoice", "sale_return", "sale_quote",
            "purchase_order", "arrival", "purchase_invoice", "purchase_return", "purchase_requisition", "vendor_price_adjust", "purchase_settle",
            "purchase_in", "other_in", "other_out", "sale_out", "material_out", "transfer",
            "shape_change", "assembly", "disassembly", "transfer_request", "material_app",
            "stock_check", "scrap_record", "scrap_disposal", "limit_issue", "position_adjust",
            "ar_receipt", "ap_payment", "ar_bill", "ap_bill", "ap_refund", "ar_refund"
        };

        static readonly string[] UpdateTypes = new string[]
        {
            "sale_order", "dispatch", "sale_invoice", "sale_return", "sale_quote",
            "purchase_order", "arrival", "purchase_invoice", "purchase_return", "arrival_reject", "purchase_requisition", "vendor_price_adjust",
            "purchase_in", "other_in", "other_out", "product_in", "material_out", "sale_out", "transfer",
            "shape_change", "assembly", "disassembly", "transfer_request", "material_app", "scrap_record", "scrap_disposal", "limit_issue", "position_adjust",
            "ar_receipt", "ap_payment", "ar_bill", "ap_bill", "ap_refund", "ar_refund"
        };

        static readonly string[] DeleteTypes = new string[]
        {
            "sale_order", "dispatch", "sale_invoice", "sale_return", "sale_quote",
            "purchase_order", "arrival", "purchase_invoice", "purchase_return", "arrival_reject",
            "purchase_requisition", "vendor_price_adjust", "purchase_settle",
            "purchase_in", "other_in", "other_out", "stock_opening", "product_in", "material_out", "sale_out", "transfer",
            "shape_change", "assembly", "disassembly", "transfer_request", "material_app", "stock_check", "scrap_record", "scrap_disposal", "limit_issue", "position_adjust",
            "ar_receipt", "ap_payment", "ar_bill", "ap_bill", "ap_refund", "ar_refund"
        };

        static readonly string[] VerifyTypes = new string[]
        {
            "sale_order", "dispatch", "sale_invoice", "sale_return", "sale_quote",
            "purchase_order", "arrival", "purchase_invoice", "purchase_return", "arrival_reject", "purchase_requisition", "vendor_price_adjust",
            "purchase_in", "other_in", "other_out", "stock_opening", "product_in", "material_out", "sale_out", "transfer",
            "shape_change", "assembly", "disassembly", "transfer_request", "material_app", "stock_check", "scrap_record", "scrap_disposal", "limit_issue", "position_adjust",
            "ar_receipt", "ap_payment", "ar_bill", "ap_bill", "ap_refund", "ar_refund"
        };

        static readonly string[] CloseTypes = VoucherCloseSpec.ComposableTypes();

        static readonly string[] GenerateTypes = new string[]
        {
            "sale_order", "dispatch", "sale_invoice", "sale_return",
            "arrival", "purchase_invoice", "purchase_return", "arrival_reject", "purchase_settle",
            "purchase_in", "product_in", "material_out", "sale_out", "transfer", "material_app"
        };

        static readonly string[] ChangeTypes = new string[] { "sale_order", "dispatch", "purchase_order", "arrival" };
        static readonly string[] ArcCreateTypes = new string[] { "project", "customer_bank", "vendor_bank", "pay_agreement" };
        static readonly string[] ArcCreateExcludedSql = new string[] { "equipment", "exchange_rate", "vendor_contact" };
        static readonly string[] ArcUpdateTypes = new string[]
        {
            "project", "customer_bank", "vendor_bank", "currency", "voucher_sign",
            "exchange_rate", "vendor_contact", "pay_agreement", "user_define", "customer_inventory", "vendor_inventory", "fa_card"
        };
        static readonly string[] ArcDeleteTypes = new string[]
        {
            "project", "customer_bank", "vendor_bank", "currency", "voucher_sign",
            "exchange_rate", "vendor_contact", "pay_agreement", "customer_inventory", "vendor_inventory"
        };

        static readonly string[] GlStateRoutes = new string[]
        {
            "gl/vouchers/void", "gl/vouchers/unvoid", "gl/vouchers/verify", "gl/vouchers/unverify",
            "gl/vouchers/sign", "gl/vouchers/unsign", "gl/vouchers/delete"
        };

        static readonly string[] QmTypes = new string[]
        {
            "qm_incoming_inspect", "qm_product_inspect", "qm_incoming_check", "qm_product_check",
            "qm_incoming_reject", "qm_product_reject", "qm_other_inspect", "qm_other_check"
        };

        // 预演模式登记为 validate、但能在预演组合里执行的路由：前三条真写是请求连接受控 SQL，由外层统一回滚；
        // arap/voucher 只拼分录，在凭证导入之前返回计划凭证（ArapVoucher.Run）。
        internal static readonly string[] DryValidateRoutes = new string[]
        {
            "vouchers/head_fix", "vouchers/so_defines", "vouchers/tax_fix", "arap/voucher"
        };

        static readonly List<ComposeEntry> AdmittedTable = BuildAdmitted();
        static readonly List<ComposeEntry> ExcludedTable = BuildExcluded();

        static List<ComposeEntry> BuildAdmitted()
        {
            List<ComposeEntry> list = new List<ComposeEntry>();
            AddVoucherAdmitted(list);
            AddArapAndLedgerAdmitted(list);
            AddGlAndArcAdmitted(list);
            return Mark(list, true);
        }

        static List<ComposeEntry> Mark(List<ComposeEntry> list, bool admitted)
        {
            for (int i = 0; i < list.Count; i++)
            {
                list[i].Admitted = admitted;
            }
            return list;
        }

        static void AddVoucherAdmitted(List<ComposeEntry> list)
        {
            Add(list, "vouchers/create", CreateTypes, new string[] { "create" }, "",
                "单据新增在请求连接 CoTrans 事务内完成");
            Add(list, "vouchers/update", UpdateTypes, new string[] { "update" }, "",
                "单据修改在请求连接 CoTrans 事务内完成（库存单据不能在同一组合里先写后改）");
            Add(list, "vouchers/delete", DeleteTypes, new string[] { "delete" }, "",
                "单据删除在请求连接 CoTrans 事务内完成");
            Add(list, "vouchers/verify", VerifyTypes, new string[] { "verify", "unverify" }, "",
                "单据审核/弃审及应收应付复核在请求连接 CoTrans 事务内完成");
            Add(list, "vouchers/close", CloseTypes, new string[] { "close", "open" }, "",
                "单据关闭/打开在请求连接 CoTrans 事务内完成");
            Add(list, "vouchers/generate", GenerateTypes, new string[] { "generate" }, SaleOutLines,
                "单据生单在请求连接 CoTrans 事务内完成（销售出库单整单、按行均可；同一组合里不能再修改刚生成的库存单据）");
            Add(list, "vouchers/change", ChangeTypes, new string[] { "change" }, "",
                "已审核单据变更在请求连接 CoTrans 事务内完成");
            Add(list, "vouchers/head_fix", new string[] { "dispatch" }, new string[] { "head_fix" }, "",
                "历史发货单表头修正为请求连接受控 SQL 事务");
            Add(list, "vouchers/so_defines", new string[] { "sale_order" }, new string[] { "so_defines" }, "",
                "销售订单表头自定义项写入为请求连接受控 SQL 事务");
            Add(list, "vouchers/tax_fix", new string[] { "sale_invoice" }, new string[] { "tax_fix" }, "",
                "销售发票行税额拆分修正为请求连接受控 SQL 事务");
            Add(list, "vouchers/position_clear", StockPosClear.KindNames, new string[] { "position_clear" }, "",
                "取消货位在请求连接 CoTrans 事务内完成");
            Add(list, "vouchers/lock", new string[] { "sale_order" }, new string[] { "lock", "unlock" }, "",
                "销售订单锁定/解锁在请求连接 CoTrans 事务内完成");
        }

        static void AddArapAndLedgerAdmitted(List<ComposeEntry> list)
        {
            Add(list, "arap/writeoff", null, null, "", "应收/应付核销在请求连接 CoTrans 事务内完成");
            Add(list, "arap/writeoff/cancel", null, null, "", "取消核销在请求连接 CoTrans 事务内完成");
            Add(list, "arap/merge", null, null, "", "并账为请求连接受控 SQL 事务");
            Add(list, "arap/transfer", null, null, "", "应收冲应付/应付冲应收在请求连接 CoTrans 事务内完成");
            Add(list, "arap/red_offset", null, null, "", "红票对冲在请求连接 CoTrans 事务内完成");
            Add(list, "arap/process/cancel", null, null, "", "取消应收应付处理在请求连接 CoTrans 事务内完成");
            Add(list, "arap/exchange_gain", null, null, "", "汇兑损益在请求连接 CoTrans 事务内完成");
            Add(list, "arap/exchange_gain/cancel", null, null, "", "取消汇兑损益在请求连接 CoTrans 事务内完成");
            Add(list, "arap/bad_debt", null, null, "", "坏账处理在请求连接 CoTrans 事务内完成");
            Add(list, "arap/voucher/delete", null, null, "", "取消制单在请求连接 CoTrans 事务内完成");
            Add(list, "arap/voucher", null, null, "dry_run", "应收应付制单分多段事务且凭证导入自行提交，只能在预演组合里预览凭证");
            Add(list, "notes/process", null, null, "", "票据处理在请求连接 CoTrans 事务内完成");
            Add(list, "notes/create", null, null, "", "票据登记在请求连接 CoTrans 事务内完成");
            Add(list, "notes/delete", null, null, "", "票据删除在请求连接 CoTrans 事务内完成");
            Add(list, "openings/arap", null, null, "", "应收/应付期初单据在请求连接 CoTrans 事务内完成");
            Add(list, "openings/post", null, null, "", "期初记账/取消记账为请求连接 CoTrans 事务（不含 module=ia，因属长时操作）");
            Add(list, "ia/estimate_cost", null, null, "", "暂估成本录入为请求连接受控 SQL 事务");
            Add(list, "ia/voucher/delete", null, null, "", "存货核算取消制单为请求连接受控 SQL 事务");
        }

        static void AddGlAndArcAdmitted(List<ComposeEntry> list)
        {
            Add(list, "gl/vouchers/unpost", null, null, "", "总账取消记账为请求连接 CoTrans 事务");
            for (int i = 0; i < GlStateRoutes.Length; i++)
            {
                Add(list, GlStateRoutes[i], null, null, "gl_sql",
                    "仅当 glStateViaService=false 时走请求连接受控 SQL 事务");
            }
            Add(list, "archives/create", ArcCreateTypes, null, "", "档案受控 SQL 新增在请求连接 CoTrans 事务内完成");
            Add(list, "archives/update", ArcUpdateTypes, null, "", "档案受控 SQL 修改在请求连接 CoTrans 事务内完成");
            Add(list, "archives/delete", ArcDeleteTypes, null, "", "档案受控 SQL 删除在请求连接 CoTrans 事务内完成");
            Add(list, "archives/person_operator", null, null, "", "人员对应操作员为请求连接受控 SQL 事务");
        }

        static List<ComposeEntry> BuildExcluded()
        {
            List<ComposeEntry> list = new List<ComposeEntry>();
            AddVoucherExcluded(list);
            AddOtherExcluded(list);
            return Mark(list, false);
        }

        static void AddVoucherExcluded(List<ComposeEntry> list)
        {
            Add(list, "sale-orders/verify", null, null, "", "旧版审核路由不参与组合，请改用 vouchers/verify");
            Add(list, "dispatches/verify", null, null, "", "旧版审核路由不参与组合，请改用 vouchers/verify");
            string[] sraRoutes = new string[] { "vouchers/create", "vouchers/update", "vouchers/delete", "vouchers/verify" };
            AddMany(list, sraRoutes, new string[] { "sale_return_apply" }, "退货申请单经 SaVoucherService 自行提交，不能共享事务");
            Add(list, "vouchers/create", new string[] { "stock_opening" }, null, "", "期初结存单新增暂未开放组合写入");
            string[] moRoutes = new string[] { "vouchers/create", "vouchers/update", "vouchers/delete", "vouchers/verify", "vouchers/generate" };
            AddMany(list, moRoutes, new string[] { "production_order" }, "生产订单写入经 U8 生产制造组件自行提交，不能共享事务");
            AddMany(list, sraRoutes, new string[] { "bom" }, "物料清单写入经 U8 物料清单组件自行提交，不能共享事务");
            AddMany(list, moRoutes, QmTypes, "质量单据写入走 UFQMCo/VO 自行提交，不能共享事务");
        }

        static void AddOtherExcluded(List<ComposeEntry> list)
        {
            Add(list, "arap/writeoff/auto", null, null, "", "自动核销含计划试算语义，暂不参与组合事务");
            AddMany(list, new string[] { "arap/process/voucher", "arap/voucher/redo" }, null,
                "应收应付处理制单/重做分多段事务且凭证保存服务自行提交，不能共享事务");
            Add(list, "ia/voucher", null, null, "", "存货核算制单分多段事务且凭证保存服务自行提交，不能共享事务");
            Add(list, "ia/post", null, null, "", "存货核算记账/恢复记账属长时操作（等待时限超过 75 秒），不能参与组合事务");
            Add(list, "ia/period_end", null, null, "", "存货核算期末处理属长时操作（等待时限超过 75 秒），不能参与组合事务");
            Add(list, "periods/close", null, null, "", "月末结账含 U8 应用服务自提交与多模块分段，不能共享事务");
            Add(list, "fa/changes/create", null, null, "", "固定资产变动单走 EAI 自行提交，不能共享事务");
            AddMany(list, DryRunModes.WorkflowRoutes, null, "审批流操作经 U8 审批服务自行提交，不能共享事务");
            Add(list, "gl/vouchers/cash_flow", null, null, "", "现金流量录入的 COM 读取不能在手工事务内执行");
            string[] glSelf = new string[]
            {
                "gl/vouchers/create", "gl/vouchers/update", "gl/vouchers/copy", "gl/vouchers/reverse", "gl/vouchers/post",
                "gl/vouchers/compact", "gl/transfer/pnl", "gl/transfer/custom", "gl/transfer/fx", "gl/options"
            };
            AddMany(list, glSelf, null, "总账该操作经 U8 应用服务或总账组件自行提交，不能共享事务");
            Add(list, "archives/person_salesperson", null, null, "", "人员业务员设置走 EAI 自行提交，不能共享事务");
            Add(list, "archives/create", ArcCreateExcludedSql, null, "", "该档案受控 SQL 新增暂未开放组合写入");
            Add(list, "archives/create", null, null, "eai_archive", EaiArchiveReason);
            Add(list, "archives/update", null, null, "eai_archive", EaiArchiveReason);
            Add(list, "archives/delete", null, null, "eai_archive", EaiArchiveReason);
        }

        static void AddMany(List<ComposeEntry> list, string[] routes, string[] types, string reason)
        {
            for (int i = 0; i < routes.Length; i++)
            {
                Add(list, routes[i], types, null, "", reason);
            }
        }

        // 登记行；Admitted 由所在的表决定（Mark）。
        static void Add(List<ComposeEntry> list, string route, string[] types, string[] ops, string condition, string reason)
        {
            ComposeEntry e = new ComposeEntry();
            e.Route = route;
            e.Types = types;
            e.Ops = ops;
            e.Condition = condition ?? "";
            e.Reason = reason;
            list.Add(e);
        }

        internal static List<ComposeEntry> AdmittedEntries()
        {
            return AdmittedTable;
        }

        internal static List<ComposeEntry> ExcludedEntries()
        {
            return ExcludedTable;
        }

        // 检查步骤是否允许组合；允许返回 null，否则返回拒绝理由（用于 400 not_composable）。不带 dry 时按正式写入判断。
        public static string Check(string route, string type, string op, Dictionary<string, object> body)
        {
            return Check(route, type, op, body, false);
        }

        public static string Check(string route, string type, string op, Dictionary<string, object> body, bool dry)
        {
            string r = Short(route);
            string kind = KindKey(r, type, body);
            string excluded = MatchExcluded(r, kind);
            if (excluded != null)
            {
                return excluded;
            }
            return MatchAdmitted(r, kind, op, dry);
        }

        static string MatchExcluded(string route, string kind)
        {
            for (int i = 0; i < ExcludedTable.Count; i++)
            {
                ComposeEntry e = ExcludedTable[i];
                if (e.Route != route)
                {
                    continue;
                }
                if (e.Condition == "eai_archive")
                {
                    continue;
                }
                if (MatchesTypes(e.Types, kind))
                {
                    return e.Reason;
                }
            }
            return null;
        }

        static string MatchAdmitted(string route, string kind, string op, bool dry)
        {
            for (int i = 0; i < AdmittedTable.Count; i++)
            {
                ComposeEntry e = AdmittedTable[i];
                if (e.Route != route || !MatchesTypes(e.Types, kind) || !MatchesOps(e.Ops, op))
                {
                    continue;
                }
                return e.Condition == "dry_run" && !dry ? e.Reason : CheckCondition(e);
            }
            return IsArchiveCrud(route) ? EaiArchiveReason : "未登记";
        }

        static string CheckCondition(ComposeEntry e)
        {
            if (e.Condition == "gl_sql" && GlStateConfig.ViaService)
            {
                return GlServiceReason;
            }
            return null;
        }

        static bool IsArchiveCrud(string route)
        {
            return route == "archives/create" || route == "archives/update" || route == "archives/delete";
        }

        static string KindKey(string route, string type, Dictionary<string, object> body)
        {
            if (route.StartsWith("archives/", StringComparison.Ordinal))
            {
                string arc = Requests.Field(body, "archive") as string;
                return arc ?? "";
            }
            return type ?? "";
        }

        static bool MatchesTypes(string[] types, string kind)
        {
            return types == null || Array.IndexOf(types, kind ?? "") >= 0;
        }

        static bool MatchesOps(string[] ops, string op)
        {
            return ops == null || Array.IndexOf(ops, op ?? "") >= 0;
        }

        // 只在预演组合里准入的路由（登记条件 dry_run）：步骤按预演解析，请求里只有预演才收的字段照收（ComposeReq）。
        public static bool DryOnly(string route)
        {
            string r = Short(route);
            for (int i = 0; i < AdmittedTable.Count; i++)
            {
                if (AdmittedTable[i].Route == r && AdmittedTable[i].Condition == "dry_run")
                {
                    return true;
                }
            }
            return false;
        }

        // 预演组合里允许的步骤：DryRunModes 为 rollback，或在 DryValidateRoutes 里。
        public static bool DryRunAllowed(string route, string type, string action, string source)
        {
            string r = Short(route);
            string mode = DryRunModes.Lookup(r, type ?? "", action ?? "", source ?? "");
            if (mode == DryRunModes.Rollback)
            {
                return true;
            }
            return mode == DryRunModes.Validate && Array.IndexOf(DryValidateRoutes, r) >= 0;
        }

        // 返回经 BillNo.Allocate（独立连接）取号的库存新增/生单卡片短码；不走独立连接取号返回 null。
        // 参照生成销售出库单不限次数：MakeOutVouch 和 BillNo.Allocate 取号都立即提交，后一步不等前一步的事务（u8-notes §8）。
        public static string StBillNoCard(string route, string type)
        {
            string r = Short(route);
            if (r != "vouchers/create" && r != "vouchers/generate")
            {
                return null;
            }
            if (r == "vouchers/generate" && type == "sale_out")
            {
                return null;
            }
            VoucherKind kind = Kinds.Find(type);
            if (kind == null || kind.Family != "st" || string.IsNullOrEmpty(kind.StType))
            {
                return null;
            }
            return kind.StType;
        }

        public static string Short(string route)
        {
            if (route == null)
            {
                return "";
            }
            return route.StartsWith(RoutePrefix, StringComparison.Ordinal) ? route.Substring(RoutePrefix.Length) : route;
        }

        // meta.features.compose：{ max_steps, max_ms, self_block_ms, routes: [...已登记与已排除的路由及原因] }。
        public static Dictionary<string, object> MetaView(int maxSteps, int maxMs)
        {
            return MetaView(maxSteps, maxMs, ComposeConfig.DefaultSelfBlockMs);
        }

        public static Dictionary<string, object> MetaView(int maxSteps, int maxMs, int selfBlockMs)
        {
            List<object> routes = new List<object>();
            for (int i = 0; i < AdmittedTable.Count; i++)
            {
                routes.Add(EntryView(AdmittedTable[i]));
            }
            for (int i = 0; i < ExcludedTable.Count; i++)
            {
                routes.Add(EntryView(ExcludedTable[i]));
            }
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["max_steps"] = maxSteps;
            d["max_ms"] = maxMs;
            d["self_block_ms"] = selfBlockMs;
            d["routes"] = routes;
            return d;
        }

        static Dictionary<string, object> EntryView(ComposeEntry e)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["route"] = e.Route;
            d["admitted"] = e.Admitted;
            if (e.Types != null)
            {
                d["types"] = (string[])e.Types.Clone();
            }
            if (e.Ops != null)
            {
                d["ops"] = (string[])e.Ops.Clone();
            }
            if (e.Condition == "gl_sql")
            {
                d["when"] = "glStateViaService=false";
                d["active"] = !GlStateConfig.ViaService;
            }
            else if (e.Condition.Length > 0)
            {
                d["when"] = e.Condition;
                if (e.Condition == "dry_run")
                {
                    // active 指正式写入：只能预演的路由恒为 false。
                    d["active"] = false;
                }
                if (e.Condition == SaleOutLines)
                {
                    d["with_lines"] = true;
                }
            }
            d["reason"] = e.Reason;
            return d;
        }
    }
}
