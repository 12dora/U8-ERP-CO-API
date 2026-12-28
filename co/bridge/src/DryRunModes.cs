using System;
using System.Collections.Generic;

namespace U8Co
{
    // 预演模式表：(路由, 单据类型或档案, action, 生单来源) → rollback | validate | plan；表里没有的组合一律 refuse（登录前 400）。
    // 从上往下第一条命中为准。* 匹配任意值（含空），qm_* 这类只带一个 * 的写法按前缀和后缀匹配。
    // rollback：真跑 U8 组件 / SQL，在事务里回读后回滚；validate：自己提交的组件（EAI、凭证导入、U8API、审批流服务等）之前停下。
    // 依据探查（各写路径的事务类别）；联调后按测试账套实测再调。meta 的 kinds[].dry_run、dry_run_routes 也从这里算。
    internal static class DryRunModes
    {
        public const string Rollback = "rollback";
        public const string Validate = "validate";
        public const string Plan = "plan";
        public const string Refuse = "refuse";
        const string Any = "*";
        const string RoutePrefix = "/u8co/v1/";

        internal static readonly string[] WorkflowRoutes = new string[]
        {
            "workflow/submit", "workflow/withdraw", "workflow/approve", "workflow/disagree", "workflow/return",
            "workflow/abandon", "workflow/resubmit"
        };

        sealed class Rule
        {
            public string Route;
            public string Type;
            public string Action;
            public string Source;
            public string Mode;
        }

        static List<Rule> Build()
        {
            List<Rule> list = new List<Rule>();
            AddVouchers(list);
            AddGl(list);
            AddArchives(list);
            // 历史发货单表头修正：受控 SQL，全部检查与下游计划在事务里做完，写入之前停下并回滚（validate）；只认 dispatch。
            Add(list, "vouchers/head_fix", "dispatch", Any, Any, Validate);
            // 销售订单表头自定义项写入：受控 SQL，检查都在事务里做完，写入之前停下并回滚（validate）；只认 sale_order。
            Add(list, "vouchers/so_defines", "sale_order", Any, Any, Validate);
            // 销售发票行税额拆分修正：受控 SQL，检查与逐行计划都在事务里做完，写入之前停下并回滚（validate）；只认 sale_invoice。
            Add(list, "vouchers/tax_fix", "sale_invoice", Any, Any, Validate);
            // 已审核单据变更：同修改，销售 bManualTrans、采购 bOutTrans 都留在桥的事务里，提交钩子回滚。
            Add(list, "vouchers/change", "dispatch", Any, Any, Rollback);
            Add(list, "vouchers/change", "sale_order", Any, Any, Rollback);
            Add(list, "vouchers/change", "purchase_order", Any, Any, Rollback);
            Add(list, "vouchers/change", "arrival", Any, Any, Rollback);
            // 取消货位：U8 组件在请求连接的事务里（实测能回滚），提交钩子回滚；只认带货位的收发单据。
            for (int i = 0; i < StockPosClear.KindNames.Length; i++)
            {
                Add(list, "vouchers/position_clear", StockPosClear.KindNames[i], Any, Any, Rollback);
            }
            AddMany(list, WorkflowRoutes, Any, Any, Validate);
            Add(list, "arap/writeoff", Any, Any, Any, Rollback);
            Add(list, "arap/writeoff/cancel", Any, Any, Any, Rollback);
            // 取消应收冲应付 / 应付冲应收 / 并账：请求连接上按 U8 取消操作执行的 SQL 写（发票回写经 clsWrite2Bill，同一连接），提交钩子回滚。
            Add(list, "arap/process/cancel", Any, Any, Any, Rollback);
            // 并账：请求连接上按 U8 界面执行的 SQL 写（含取号过程），提交钩子回滚。
            Add(list, "arap/merge", Any, Any, Any, Rollback);
            // 应收冲应付 / 应付冲应收：请求连接上的 SQL 和销售发票回写组件（不自行提交），提交钩子回滚。
            Add(list, "arap/transfer", Any, Any, Any, Rollback);
            // 红票对冲：U8 的 AP_JZ_Red 加入请求连接的事务（实测能回滚），核对之后提交钩子回滚。
            Add(list, "arap/red_offset", Any, Any, Any, Rollback);
            // 票据处理：请求连接上按 U8 界面执行的 SQL 写（含取号过程），提交钩子回滚。
            Add(list, "notes/process", Any, Any, Any, Rollback);
            // 票据登记、删除：票据行是请求连接上的 SQL，收款单是 UFAPBO（同一事务），提交钩子回滚。
            Add(list, "notes/create", Any, Any, Any, Rollback);
            Add(list, "notes/delete", Any, Any, Any, Rollback);
            // 自动核销的 dry_run 是它自己的试算（ArapAutoWriteoff.Dry），不经 DryRun。
            Add(list, "arap/writeoff/auto", Any, Any, Any, Plan);
            // 制单：Prepare 算完、提交之前停（计划凭证在 detail）；凭证导入会自行提交。
            Add(list, "arap/voucher", Any, Any, Any, Validate);
            Add(list, "arap/voucher/delete", Any, Any, Any, Rollback);
            // 凭证重做：闸门、重拼分录和前后对比在事务里做完、回滚后带对比结果停下（DryRun.StopWith），凭证导入会自行提交。
            Add(list, "arap/voucher/redo", Any, Any, Any, Validate);
            // 处理制单：同制单，Prepare 算完、提交之前停（计划凭证在 detail）。
            Add(list, "arap/process/voucher", Any, Any, Any, Validate);
            // 汇兑损益、取消汇兑损益：请求连接上的脚本和发票回写组件（不自行提交），提交钩子回滚。
            Add(list, "arap/exchange_gain", Any, Any, Any, Rollback);
            Add(list, "arap/exchange_gain/cancel", Any, Any, Any, Rollback);
            // 坏账处理（发生、收回、计提）：请求连接上的脚本和销售发票回写组件（不自行提交），提交钩子回滚。
            Add(list, "arap/bad_debt", Any, Any, Any, Rollback);
            // 期初记账 / 取消记账：请求连接上的 SQL，提交钩子回滚。
            Add(list, "openings/post", Any, Any, Any, Rollback);
            // 应收 / 应付期初单据：与 ar_bill / ap_bill 相同，UFAPBO 在请求连接的事务里，提交钩子回滚。
            Add(list, "openings/arap", Any, Any, Any, Rollback);
            // 月末结账 / 取消结账：常规路径在请求连接的事务里回滚（总账预演不经服务，PeriodClose.Run）；
            // 其余已实测设置的存货核算结账在事务回滚后停在 U8IARPASrv 之前（不调用组件），运行时以 validate 模式结束（见 MetaDryRun.Notes）。
            Add(list, "periods/close", Any, Any, Any, Rollback);
            // 存货核算记账、期末处理：按仓库核算、全月平均法等常规设置走请求连接上的脚本，提交钩子回滚（rollback）；
            // 其余已实测设置的前向路径由 U8 组件自行提交，预演仅做只读预检并停在组件之前，运行时以 validate 模式结束（见 MetaDryRun.Notes）。
            Add(list, "ia/post", Any, Any, Any, Rollback);
            Add(list, "ia/period_end", Any, Any, Any, Rollback);
            // 存货核算制单：Prepare 的事务（取外部业务号）走到提交点由钩子回滚并结束，不调用保存服务（同 arap/voucher）；
            // 取消制单整笔在事务里，回滚。
            Add(list, "ia/voucher", Any, Any, Any, Validate);
            Add(list, "ia/voucher/delete", Any, Any, Any, Rollback);
            // 存货核算暂估成本录入：请求连接上的 SQL 和存储过程，没有自行提交，提交钩子回滚。
            Add(list, "ia/estimate_cost", Any, Any, Any, Rollback);
            // 固定资产变动单新增：EAI 组件 Transact 自行提交，检查做完停在调用之前（validate）。
            Add(list, "fa/changes/create", Any, Any, Any, Validate);
            // 组合写入：单外层 CoTrans 事务，预演在全部步骤完成后回滚（ComposeRun）。
            Add(list, ComposeReq.ShortName, Any, Any, Any, Rollback);
            return list;
        }

        // 单据类型逐个列出（Kinds.cs 现有的类型和它们支持的操作）；以后新增的类型不在表里，预演一律 refuse，核实后再加。
        // 每行：类型名，然后是 rollback 的操作，"|" 之后是 validate 的操作。生单按类型列，来源不限（Kinds.Sources 已在登录前核对）。
        // 生产订单新增 / 修改 / 删除 / 审核、物料清单走 U8API（自行提交）；检验单生单、质量单据删除（含报检单删除前的弃审）
        // 调 VoucherOperate 自行提交。生产订单关闭 / 打开是请求连接上的存储过程，可回滚。
        static readonly string[] VoucherKinds = new string[]
        {
            // 销售订单参照报价单（SaleGenQuote）同新增，在请求连接的事务里。vouchers/close 由 VoucherCloseSpec 统一派生（均为 rollback）。
            "sale_order create update delete verify lock generate",
            "dispatch create update delete verify generate",
            "sale_invoice create update delete verify generate",
            "sale_return create update delete verify generate",
            // 退货申请单：销售 CO（VT 34）的保存、删除、审核转给 SaVoucherService 自行提交（ReturnsApplyTran），停在调用之前。
            "sale_return_apply | create update delete verify",
            // 销售报价单：销售 CO（VT 21）的保存、删除、审核、关闭在请求连接的事务里（同销售订单），回滚。
            "sale_quote create update delete verify",
            "purchase_order create update delete verify generate",
            // 到货单关闭 / 打开（VoucherClose）在请求连接的事务里。
            "arrival create update delete verify generate",
            "purchase_invoice create update delete verify generate",
            "purchase_return create update delete verify generate",
            "arrival_reject update delete verify generate",
            "purchase_requisition create update delete verify",
            "vendor_price_adjust create update delete verify",
            // 采购结算单：自动结算（bRdBVAutoSettle）、删除都在请求连接的事务里（测试账套实测可回滚）；
            // 手工结算（PuSettleMan）是请求连接上的 SQL，同样在事务里。
            "purchase_settle create delete generate",
            "purchase_in create update delete verify generate",
            "other_in create update delete verify",
            "other_out create update delete verify",
            // 期初结存新增、修改、删除、审核均经 USERPCO 在请求连接的事务里。
            "stock_opening create update delete verify",
            "product_in create update delete verify generate",
            "material_out create update delete verify generate",
            "sale_out create update delete verify generate",
            "transfer create update delete verify generate",
            "shape_change create update delete verify",
            "assembly create update delete verify",
            "disassembly create update delete verify",
            "transfer_request create update delete verify",
            // 领料申请单：USERPCO 在请求连接的事务里，同调拨申请单；参照生产订单生单同材料出库（MfgGen）。
            "material_app create update delete verify generate",
            "stock_check create update delete verify",
            "scrap_record create update delete verify",
            "scrap_disposal create update delete verify",
            "limit_issue create update delete verify",
            // 货位调整单：USERPCO 在请求连接的事务里，同形态转换单。
            "position_adjust create update delete verify",
            // 生产订单参照销售订单生成（MoGen）：U8 生产订单生成组件按行自己提交，闸门查完停；关闭 / 打开由 VoucherCloseSpec 派生为 rollback。
            "production_order | create update delete verify generate",
            "bom | create update delete verify",
            // 报检单单独弃审（unconfirm）由 U8 自己提交（QmInsUnverify）。
            "qm_incoming_inspect generate | delete verify",
            "qm_product_inspect generate | delete verify",
            "qm_incoming_check | generate delete update",
            "qm_product_check | generate delete update",
            // 不良品处理单：保存、修改、审核、弃审、删除都由 U8 自己提交（QmRejGen / QmRejEdit / QmRejOps）。
            "qm_incoming_reject | generate verify delete update",
            "qm_product_reject | generate verify delete update",
            // 其他报检单新增、审核、弃审、删除，其他检验单生单、审核、弃审、删除：VO 接口，都由 U8 自己提交（QmOthIns / QmOthChk / QmOthOps）。
            // 修改：VoucherOperate(update) 与 VO 的 UpdateVoucher 都由 U8 自己提交（QmEdit / QmOthEdit）。
            "qm_other_inspect | create verify delete update",
            "qm_other_check | generate verify delete update",
            "ar_receipt create update delete verify",
            "ap_payment create update delete verify",
            "ar_bill create update delete verify",
            "ap_bill create update delete verify",
            // 供应商退款、客户退款：同收付款单，UFAPBO 在请求连接的事务里。
            "ap_refund create update delete verify",
            "ar_refund create update delete verify"
        };

        // 必须写在 VoucherKinds（以及 Build 用到的其他静态数组）之后：静态字段按文本顺序初始化。
        static readonly List<Rule> Rules = Build();

        // 模式表里列出的单据类型名（--selftest 核对它们都在 Kinds.cs 里）。
        internal static List<string> VoucherKindNames()
        {
            List<string> names = new List<string>();
            for (int i = 0; i < VoucherKinds.Length; i++)
            {
                names.Add(VoucherKinds[i].Split(' ')[0]);
            }
            return names;
        }

        static void AddVouchers(List<Rule> list)
        {
            for (int i = 0; i < VoucherKinds.Length; i++)
            {
                string[] parts = VoucherKinds[i].Split(' ');
                string mode = Rollback;
                for (int j = 1; j < parts.Length; j++)
                {
                    if (parts[j] == "|")
                    {
                        mode = Validate;
                        continue;
                    }
                    Add(list, "vouchers/" + parts[j], parts[0], Any, Any, mode);
                }
            }
            string[] closable = VoucherCloseSpec.AllClosableTypes();
            for (int i = 0; i < closable.Length; i++)
            {
                Add(list, "vouchers/close", closable[i], Any, Any, Rollback);
            }
        }

        static void AddGl(List<Rule> list)
        {
            // 作废、取消作废、审核、弃审、出纳签字、取消签字、删除：实际执行经 U8 应用服务（glStateViaService），
            // 预演不论开关都走 SQL 路径，事务里写完由提交钩子回滚（GlOps.Run），与迁移前一致。
            string[] state = new string[] { "void", "unvoid", "verify", "unverify", "sign", "unsign", "delete" };
            for (int i = 0; i < state.Length; i++)
            {
                Add(list, "gl/vouchers/" + state[i], Any, Any, Any, Rollback);
            }
            // 新增 / 修改经 U8 应用服务保存，记账走 TransactionScope + VouchPostAll：都停在调用之前。
            Add(list, "gl/vouchers/create", Any, Any, Any, Validate);
            Add(list, "gl/vouchers/update", Any, Any, Any, Validate);
            Add(list, "gl/vouchers/post", Any, Any, Any, Validate);
            // 取消记账：请求连接上的一个事务（GlUnpost），走到提交点由钩子回滚。
            Add(list, "gl/vouchers/unpost", Any, Any, Any, Rollback);
            // 红字冲销：Prepare 的事务（取外部业务号）走到提交点由钩子回滚并结束，不调用保存服务（同 arap/voucher）。
            Add(list, "gl/vouchers/reverse", Any, Any, Any, Validate);
            // 复制凭证：同 create，停在保存之前。
            Add(list, "gl/vouchers/copy", Any, Any, Any, Validate);
            // 现金流量录入：请求连接上的一个事务（GlCashFlow），组件保存、回读后走到提交点由钩子回滚。
            Add(list, "gl/vouchers/cash_flow", Any, Any, Any, Rollback);
            // 期间损益结转：U8 组件生成、分录核对完停在 U8 应用服务保存之前（GlPnl.Preview）；
            // 自定义转账：算完、校验完停在 U8 应用服务保存之前（GlTransfer.Preview）。
            Add(list, "gl/transfer/pnl", Any, Any, Any, Validate);
            Add(list, "gl/transfer/custom", Any, Any, Any, Validate);
            // 汇兑损益结转：组件算完、分录核对完停在 U8 应用服务保存之前（GlFx.Preview）。
            Add(list, "gl/transfer/fx", Any, Any, Any, Validate);
            // 凭证整理、总账选项修改：U8 总账 .NET 组件自己提交，闸门和计划做完停在组件之前（GlCompact、GlOptions.Preview）。
            Add(list, "gl/vouchers/compact", Any, Any, Any, Validate);
            Add(list, "gl/options", Any, Any, Any, Validate);
        }

        // 档案的「类型」列是 archive。项目、客户 / 供应商银行是桥自己的 SQL；币种、凭证类别的修改删除是 SQL，新增走 EAI 式组件；
        // 其余（EAI Transact、客户联系人 EAI）一律 validate。
        static void AddArchives(List<Rule> list)
        {
            for (int i = 0; i < ArcCustomerOps.Ops.Length; i++)
            {
                Add(list, "archives/" + ArcCustomerOps.Ops[i], Any, Any, Any, Validate);
            }
            // 人员设置 / 取消业务员（ArcSalesperson）：校验完停在 EAI 之前。
            Add(list, "archives/" + ArcSalesperson.Op, Any, Any, Any, Validate);
            // 人员对应操作员（ArcPersonOperator）：受控 SQL 照常写、回读，提交钩子回滚（rollback）。
            Add(list, "archives/" + ArcPersonOperator.Op, Any, Any, Any, Rollback);
            string[] ops = new string[] { "archives/create", "archives/update", "archives/delete" };
            AddMany(list, ops, "project", Any, Rollback);
            AddMany(list, ops, "project_category", Any, Rollback);
            AddMany(list, ops, "customer_bank", Any, Rollback);
            AddMany(list, ops, "vendor_bank", Any, Rollback);
            string[] sqlOps = new string[] { "archives/update", "archives/delete" };
            AddMany(list, sqlOps, "currency", Any, Rollback);
            AddMany(list, sqlOps, "voucher_sign", Any, Rollback);
            // 汇率、供应商联系人：新增、修改、删除均为受控 SQL（提交钩子回滚）。
            AddMany(list, ops, "exchange_rate", Any, Rollback);
            AddMany(list, ops, "vendor_contact", Any, Rollback);
            // 设备台账：仅支持新增，受控 SQL（提交钩子回滚）。
            AddMany(list, new string[] { "archives/create" }, "equipment", Any, Rollback);
            // 收付款协议（新增、修改、删除）、自定义项档案和客户、供应商存货对照的修改、两种存货对照的删除：受控 SQL。
            AddMany(list, ops, "pay_agreement", Any, Rollback);
            AddMany(list, new string[] { "archives/update" }, "user_define", Any, Rollback);
            AddMany(list, sqlOps, ArcPairWrite.Contra, Any, Rollback);
            AddMany(list, sqlOps, ArcPairWrite.VenContra, Any, Rollback);
            // 固定资产卡片（ArcFaWrite、FaCardEdit）：新增、修改、撤销新增均为受控 SQL，照常写、回读，提交钩子回滚。
            AddMany(list, ops, "fa_card", Any, Rollback);
            AddMany(list, ops, Any, Any, Validate);
        }

        static void AddMany(List<Rule> list, string[] routes, string type, string action, string mode)
        {
            for (int i = 0; i < routes.Length; i++)
            {
                Add(list, routes[i], type, action, Any, mode);
            }
        }

        static void Add(List<Rule> list, string route, string type, string action, string source, string mode)
        {
            Rule rule = new Rule();
            rule.Route = route;
            rule.Type = type;
            rule.Action = action;
            rule.Source = source;
            rule.Mode = mode;
            list.Add(rule);
        }

        // 单据类路由：type 是单据类型，source 是生单来源类型名（可空）。路由带不带 /u8co/v1/ 前缀都可以。
        public static string Mode(string route, VoucherKind type, string action, string source)
        {
            return Lookup(route, type == null ? "" : type.Name, action, source);
        }

        // 按类型名（档案路由传 archive）查。
        public static string Lookup(string route, string type, string action, string source)
        {
            string r = Short(route);
            for (int i = 0; i < Rules.Count; i++)
            {
                Rule rule = Rules[i];
                if (rule.Route == r && Match(rule.Type, type) && Match(rule.Action, action) && Match(rule.Source, source))
                {
                    return rule.Mode;
                }
            }
            return Refuse;
        }

        // 一张已解析的任务：档案路由按 body.archive，其余按 Type / Action / Source。
        public static string ModeOf(WorkItem item, Dictionary<string, object> body)
        {
            string route = Short(item.Path);
            string type = item.Type == null ? "" : item.Type.Name;
            if (route.StartsWith("archives/", StringComparison.Ordinal))
            {
                type = Requests.Field(body, "archive") as string ?? "";
            }
            string source = item.Source == null ? "" : item.Source.Name;
            return Lookup(route, type, item.Action ?? "", source);
        }

        // meta 用：该路由的规则里出现过的具名类型（不含 *），按表内顺序。
        internal static List<string> NamedTypes(string route)
        {
            List<string> names = new List<string>();
            string r = Short(route);
            for (int i = 0; i < Rules.Count; i++)
            {
                string t = Rules[i].Type;
                if (Rules[i].Route == r && t != Any && t.IndexOf('*') < 0 && !names.Contains(t))
                {
                    names.Add(t);
                }
            }
            return names;
        }

        internal static bool Match(string pattern, string value)
        {
            string v = value ?? "";
            if (pattern == Any)
            {
                return true;
            }
            int star = pattern.IndexOf('*');
            if (star < 0)
            {
                return pattern == v;
            }
            string head = pattern.Substring(0, star);
            string tail = pattern.Substring(star + 1);
            return v.Length >= head.Length + tail.Length
                && v.StartsWith(head, StringComparison.Ordinal) && v.EndsWith(tail, StringComparison.Ordinal);
        }

        static string Short(string route)
        {
            if (route == null)
            {
                return "";
            }
            return route.StartsWith(RoutePrefix, StringComparison.Ordinal) ? route.Substring(RoutePrefix.Length) : route;
        }
    }
}
