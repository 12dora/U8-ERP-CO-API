using System;

namespace U8Co
{
    // --selftest 的权限部分之二：功能 id 与目录核对（CheckIds 起，Pins、Expect 等共用函数在 PermSelfTest.cs）。
    internal static partial class PermSelfTest
    {
        // 核对过的功能 id：持有正确的 id 放行，持有原先误登记的 id（补料申请单、作废、付款条件等）拒绝。
        static void CheckIds()
        {
            Pins("mo close", MoClose.CloseRule, "MO03001CLS", "MO02009CLOSE");
            Pins("mo open", MoClose.OpenRule, "MO03001UNC", "MO03009OPEN");
            Pins("mo create", MoCreate.CreateRule, "MO02001N", "MO03009N");
            Pins("mo delete", MoDelete.DeleteRule, "MO03001D", "MO02009D");
            Pins("mo update", MoUpdate.UpdateRule, "MO02001M", "MO03009M");
            // 子件增删改：持有修改（MO02001M）不等于持有子件修改；已审核的子件修改、变更各自独立。
            Pins("mo components", MoComp.CompRule, "MO02001IM", "MO02001M");
            Pins("mo components list", MoComp.CompRule, "MO03001IM", "MO03002IM");
            Pins("mo components audited", MoComp.AuditCompRule, "MO03002IM", "MO02001IM");
            Pins("mo change audited", MoComp.AuditChangeRule, "MO03002M", "MO02001M");
            // 已审核单据变更：各类型的「变更」功能 id，「录入」不放行；数据权限对象同读取规则。
            Pins("dispatch change", VoucherChange.RuleKey("dispatch"), "SA03020113", "SA03020101");
            Pins("so change", VoucherChange.RuleKey("sale_order"), "SA03010105", "SA03010101");
            Pins("po change", VoucherChange.RuleKey("purchase_order"), "PU0306", "PU0301");
            Pins("arrival change", VoucherChange.RuleKey("arrival"), "PU04200112", "PU04200107");
            Expect("change objs", SameObjs("dispatch") && SameObjs("sale_order") && SameObjs("purchase_order"));
            Pins("purchase order", "voucher:purchase_order", "PU0301", "PU0302");
            Pins("purchase order window", "voucher:purchase_order", "PU0310", "PU0302");
            Pins("sale invoice", "voucher:sale_invoice", "SA03030202", "SA03030204");
            Pins("stock opening", "report:opening_balance:stock", "ST000101", "ST0102");
            Pins("stock opening voucher", "voucher:stock_opening", "ST000101", "ST0102");
            Pins("position", "archive:position", "AS030Q", "AS014Q");
            Pins("customer inventory", "archive:customer_inventory", "AS1204Q", "AS1204");
            Pins("pay agreement", "archive:pay_agreement", "AS60202", "AS011Q");
            Pins("pay agreement browse", "archive:pay_agreement", "AS60201", "AS011Q");
            Pins("customer invoice company", "archive:customer_invoice_company", "AS011Q", "AS60202");
            // 设置业务员：AS020T；放行人员档案编辑 AS020 / 查询 AS020Q 不连带。
            Pins("person salesperson", ArcSalesperson.RuleKey, "AS020T", "AS020");
            // 对应操作员：AS020R；编辑 AS020、设置业务员 AS020T 不连带。
            Pins("person operator", ArcPersonOperator.RuleKey, "AS020R", "AS020");
            Pins("person operator vs salesperson", ArcPersonOperator.RuleKey, "AS020R", "AS020T");
            CheckAuthCatalogIds();
            CheckFamilyIds();
            CheckBinAndInspectIds();
            // admin 只认 Supervisor：Funcs 里有 admin 行（如某年收回的主管）不算。
            PermRule bank = PermRegistry.ForKey("archive:aa_bank");
            PermContext stale = Ctx();
            stale.Funcs.Add("Admin");
            PermContext sup = Ctx();
            sup.Supervisor = true;
            Expect("ids admin", !stale.Has("admin") && !stale.HasAny(bank.Auths) && sup.HasAny(bank.Auths));
        }

        // 按 U8 授权目录（UA_Auth 名称）更正的 id：持有正确的 id 放行，持有原先误登记的 id（远程发送、成套件、收发类别查询、
        // 收款单删除 / 录入、我的账表、凭证整理、发运方式、明细账等）拒绝。
        static void CheckAuthCatalogIds()
        {
            Pins("ar bill", "voucher:ar_bill", "AR21101", "AR010301");
            Pins("ap bill", "voucher:ap_bill", "AP0601021", "AP010301");
            Pins("position write", ArcGuard.RuleKey("position", "update"), "AS030", "AS014");
            Pins("bank", "archive:bank", "AS013Q", "AS016Q");
            Pins("bank write", ArcGuard.RuleKey("bank", "create"), "AS013", "AS016Q");
            Pins("writeoff", PermRegistry.WriteoffKey("AR"), "AR050201", "AR050203");
            Pins("writeoff auto", PermRegistry.WriteoffAutoKey("AP"), "AP050202", "AP0503");
            Pins("writeoff cancel", PermRegistry.WriteoffCancelKey("AR"), "AR0807", "AR050203");
            Pins("process cancel", PermRegistry.ProcCancelKey("AP"), "AP0807", "AP0502");
            Pins("exgain cancel", PermRegistry.ExGainKey("AR", true), "AR0807", "AR050203");
            Pins("writeoff list", "report:arap_writeoffs:ar", "AR060107", "AR0601");
            Pins("customer contact", ArcGuard.RuleKey("customer_contact", "create"), "CS020204", "AS011");
            Pins("close status", "report:close_status", "GL1512", "GL0202");
            Pins("trade class", "archive:trade_class", "AS050Q", "AS013Q");
            Pins("expense item", "archive:expense_item", "AS024Q", "AS050Q");
            Pins("expense item write", ArcGuard.RuleKey("expense_item", "delete"), "AS024", "AS024Q");
            CheckInventoryCreate();
            Pins("rd style", "archive:rd_style", "AS016Q", "AS006Q");
            Pins("rd style write", ArcGuard.RuleKey("rd_style", "delete"), "AS016", "AS006");
            Pins("ar aging", "report:arap_aging:ar", "AR060301", "AR060202_01");
            Pins("ar note discount", PermRegistry.NotesProcKey("AR", "discount"), "AR240205", "AR240206");
            Pins("ap note settle", PermRegistry.NotesProcKey("AP", "settle"), "AP240203", "AP240205");
            Pins("ap note return", PermRegistry.NotesProcKey("AP", "return"), "AP240202", "AP240205");
            Pins("writeoff list pick", "report:arap_writeoffs:ap", "AP0503", "AP0601");
            Pins("process list pick", ArapProcListReq.KeyOf("AR"), "AR0503", "AR0601");
            Pins("qm other list", "voucher:qm_other_inspect", "QM030601", "QM02010101");
            Pins("qm other check list", "voucher:qm_other_check", "QM030603", "QM02010201");
            // 存货核算暂估成本录入 IA0020，放行记账 IA2004 不连带。
            Pins("ia estimate cost", IaEstimateReq.RuleKey, "IA0020", "IA2004");
            // 固定资产变动单新增 FA1602，放行卡片新增 FA1502 不连带。
            Pins("fa change", FaChangeReq.RuleKey, "FA1602", "FA1502");
            // 固定资产卡片修改 FA1505（K122），放行卡片新增 FA1502、删除 FA1506 不连带。
            Pins("fa card update", ArcGuard.RuleKey(ArcFa.Name, "update"), "FA1505", "FA1502");
            Pins("fa card create not update", ArcGuard.RuleKey(ArcFa.Name, "create"), "FA1502", "FA1505");
        }

        // 存货新增只认「存货档案编辑」AS009：查询 AS009Q、删除 AS009D、批改 AS009M 都不放行，403 no_permission；
        // 存货新增由桥检查功能权限。
        static void CheckInventoryCreate()
        {
            string key = ArcGuard.RuleKey("inventory", "create");
            string[] bad = new string[] { "AS009Q", "AS009D", "AS009M", "AS011" };
            for (int i = 0; i < bad.Length; i++)
            {
                Pins("inventory create " + bad[i], key, "AS009", bad[i]);
            }
            PermRule rule = PermRegistry.ForKey(key);
            PermContext yes = Ctx();
            yes.Funcs.Add("AS009");
            PermCheck.RequireRule(yes, rule);
            bool denied = false;
            PermContext no = Ctx();
            no.Funcs.Add("AS009Q");
            try
            {
                PermCheck.RequireRule(no, rule);
            }
            catch (BridgeException ex)
            {
                denied = ex.Status == 403 && ex.Code == "no_permission" && ex.Message == "没有存货档案新增权限";
            }
            Expect("inventory create denied", denied);
        }

        // 按角色分族的报表：每条键固定一个真实功能 id（持有放行），另取一个别的报表的 id 当错的（持有拒绝）；存货金额遮蔽 id。
        static void CheckFamilyIds()
        {
            Pins("qm ind incoming", "report:qm_indicators:incoming", "QM040125_01", "QM040329_01");
            Pins("qm ind product", "report:qm_indicators:product", "QM040329_01", "QM040125_01");
            Pins("qm rate incoming", "report:qm_pass_rate:incoming", "QM040101_01", "QM040301_01");
            Pins("qm rate product", "report:qm_pass_rate:product", "QM040301_01", "QM040101_01");
            Pins("production daily", "report:production_daily", "ASM0301", "MO04005_01");
            Pins("mo progress", "report:mo_progress", "MO04005_01", "MO03005Q");
            Pins("mo consumption", "report:mo_consumption", "MO03005Q", "ASM0301");
            Pins("mo lines", "report:mo_lines", "MO04002_01", "MO04005_01");
            Pins("stock age", "report:stock_age", "ST020205_01", "ST020301_01");
            Pins("stock forecast", ReportsStockForecastReq.RuleKey, "ST020303_01", "ST020301_01");
            Pins("sales margin", ReportsSalesMarginReq.RuleKey, "SA040504_01", "SA030105_01");
            Pins("purchase analysis", "report:purchase_analysis", "PU050307_01", "PU050314_01");
            Pins("arrival otif", "report:arrival_otif", "PU050314_01", "PU050307_01");
            Pins("receipts", "report:receipts_payments:ar", "AR0601031", "AP0601031");
            Pins("payments", "report:receipts_payments:ap", "AP0601031", "AR0601031");
            Pins("notes due ar", "report:notes_due:ar", "AR2231", "AP2231");
            Pins("notes due ap", "report:notes_due:ap", "AP2231", "AR2231");
            Pins("open orders", "report:open_orders", "SA030105_01", "SA03010104");
            Pins("price history", "report:sales_price_history", "SA031209", "SA030105_01");
            Pins("customer churn", "report:customer_churn", "SA040401_01", "SA031209");
            Pins("dispatch match", "report:dispatch_match", "SA040405_01", "SA030105_01");
            Pins("sales otif", "report:sales_otif", "SA030105_01", "SA03010104");
            Pins("cash flow", "report:cash_flow", "GL1302", "GL1512");
            Pins("cash flow detail", "report:cash_flow_detail", "GL1301", "GL1302");
            Pins("cash flow vouchers", "report:cash_flow_vouchers", "GL0214", "GL1301");
            Pins("bank diary", "report:bank_diary", "GL040301", "GL040101");
            Pins("cash diary", "report:cash_diary", "GL040101", "GL040301");
            Pins("funds daily", "report:funds_daily", "GL040501", "GL040301");
            Pins("close check", "report:close_check", "GL1520", "GL1302");
            Pins("ia anomalies", "report:ia_anomalies", "IA3017_01", "IA2004");
            Pins("ia journal", "report:ia_journal", "IA3004_01", "IA3002_01");
            Pins("ia ledger", "report:ia_ledger", "IA3002_01", "IA3004_01");
            Pins("ia en summary", "report:ia_en_summary", "IA3018_01", "IA3002_01");
            Pins("cost unit", "report:cost_unit", "CA0504_01", "IA3017_01");
            Pins("ca inputs", "report:ca_inputs", "CA0305", "CA0504_01");
            Pins("cost finished", "report:cost_finished", "CA0512_01", "CA0504_01");
            Pins("cost wip", "report:cost_wip", "CA0513_01", "CA0512_01");
            Pins("amount mask", PermRegistry.AmountRule, PermRegistry.AmountAuth, "IA3017_01");
            CheckWorkIds();
        }

        // 待制单清单（列表查询，不是生成按钮 AR0508 / AP0508）和系统选项（各模块选项查询，不是选项设置）。
        static void CheckWorkIds()
        {
            Pins("pending ar", "report:arap_pending_vouchers:ar", "AR0402", "AR0508");
            Pins("pending ap", "report:arap_pending_vouchers:ap", "AP0402", "AP0508");
            Pins("options gl", "report:options", "GL010801", "GL010802");
            Pins("options ar", "report:options:ar", "AR0808", "AR0808B");
            Pins("options ap", "report:options:ap", "AP0808", "AP0808B");
            Pins("options sa", "report:options:sa", "SA0201", "SA0202");
            Pins("options pu", "report:options:pu", "PU0205", "GL010801");
            Pins("options st", "report:options:st", "ST0000001", "GL010801");
            Pins("options ia", "report:options:ia", "IA000001", "IA000002");
            Pins("options ca", "report:options:ca", "CA010101", "GL010801");
        }

        static bool SameObjs(string kind)
        {
            PermRule change = PermRegistry.ForKey(VoucherChange.RuleKey(kind));
            PermRule read = PermRegistry.ForKey("voucher:" + kind);
            if (change == null || read == null || change.Objs.Length != read.Objs.Length)
            {
                return false;
            }
            for (int i = 0; i < read.Objs.Length; i++)
            {
                if (change.Objs[i].Obj != read.Objs[i].Obj || change.Objs[i].Column != read.Objs[i].Column
                    || change.Objs[i].Mode != read.Objs[i].Mode)
                {
                    return false;
                }
            }
            return true;
        }

        // 来料报检单弃审（QM02010107，不连带产品报检单的 QM02020107）；取消货位 ST010813（放行录入 ST010806 不连带）。
        static void CheckBinAndInspectIds()
        {
            Pins("qm incoming unverify", "write:qm_incoming_inspect:unverify", "QM02010107", "QM02020107");
            Pins("qm product unverify", "write:qm_product_inspect:unverify", "QM02020107", "QM02010107");
            Pins("qm incoming update in wf", "write:qm_incoming_check:update_in_wf", "QM02010211", "QM02010203");
            Pins("qm product update in wf", "write:qm_product_check:update_in_wf", "QM02020211", "QM02020203");
            Pins("qm product update", "write:qm_product_check:update", "QM02020203", "QM02020211");
            for (int i = 0; i < StockPosClear.KindNames.Length; i++)
            {
                Pins("position clear " + StockPosClear.KindNames[i], StockPosClear.RuleKey(StockPosClear.KindNames[i]),
                    "ST010813", "ST010806");
            }
            CheckCloseIds();
        }

        // 全部经 VoucherClose 分派的可关闭单据类型的功能 id（PermRegistryClose）：持有关闭 / 打开 id 放行，持有查询 / 录入或另一动作 id 拒绝。
        static void CheckCloseIds()
        {
            Pins("sale_order close", VoucherCloseSpec.PermKey("sale_order", "close"), "SA03010102", "SA03010119");
            Pins("sale_order open", VoucherCloseSpec.PermKey("sale_order", "open"), "SA03010119", "SA03010102");
            Pins("purchase_order close", VoucherCloseSpec.PermKey("purchase_order", "close"), "PU0304", "PU0330");
            Pins("purchase_order open", VoucherCloseSpec.PermKey("purchase_order", "open"), "PU0330", "PU0304");
            Pins("arrival close", VoucherCloseSpec.PermKey("arrival", "close"), "PU04200103", "PU04200101");
            Pins("arrival open", VoucherCloseSpec.PermKey("arrival", "open"), "PU04200103", "PU04200102");
            Pins("purchase_requisition close", VoucherCloseSpec.PermKey("purchase_requisition", "close"), "PU04100104", "PU04100122");
            Pins("purchase_requisition open", VoucherCloseSpec.PermKey("purchase_requisition", "open"), "PU04100122", "PU04100104");
            Pins("dispatch close", VoucherCloseSpec.PermKey("dispatch", "close"), "SA03020105", "SA03020106");
            Pins("dispatch open", VoucherCloseSpec.PermKey("dispatch", "open"), "SA03020106", "SA03020105");
            Pins("sale_return close", VoucherCloseSpec.PermKey("sale_return", "close"), "SA03020205", "SA03020206");
            Pins("sale_return open", VoucherCloseSpec.PermKey("sale_return", "open"), "SA03020206", "SA03020205");
            Pins("sale_quote close", VoucherCloseSpec.PermKey(SaleQuoteRead.KindName, "close"), "SA03000104", "SA03000112");
            Pins("sale_return_apply close", VoucherCloseSpec.PermKey("sale_return_apply", "close"), "SA03250105", "SA03250106");
            Pins("sale_return_apply open", VoucherCloseSpec.PermKey("sale_return_apply", "open"), "SA03250106", "SA03250105");
            Pins("sale_quote open", VoucherCloseSpec.PermKey(SaleQuoteRead.KindName, "open"), "SA03000112", "SA03000104");
            Pins("purchase_return close", VoucherCloseSpec.PermKey("purchase_return", "close"), "PU04200203", "PU04200201");
            Pins("purchase_return open", VoucherCloseSpec.PermKey("purchase_return", "open"), "PU04200203", "PU04200202");
            Pins("material_app close", VoucherCloseSpec.PermKey(MaterialApp.KindName, "close"), "ST011903", "ST011901");
            Pins("material_app open", VoucherCloseSpec.PermKey(MaterialApp.KindName, "open"), "ST011903", "ST011902");
            Pins("transfer_request close", VoucherCloseSpec.PermKey("transfer_request", "close"), "ST01130104", "ST01130101");
            Pins("transfer_request open", VoucherCloseSpec.PermKey("transfer_request", "open"), "ST01130104", "ST01130102");
            string[] types = VoucherCloseSpec.ComposableTypes();
            for (int i = 0; i < types.Length; i++)
            {
                Expect("close perm " + types[i], VoucherClose.RuleFor(types[i], "close") != null
                    && VoucherClose.RuleFor(types[i], "open") != null);
            }
            bool denied = false;
            try
            {
                VoucherClose.RuleFor("unregistered_close_kind", "close");
            }
            catch (BridgeException ex)
            {
                denied = ex.Status == 403 && ex.Code == "no_permission";
            }
            Expect("close perm missing refuses", denied);
        }
    }
}
