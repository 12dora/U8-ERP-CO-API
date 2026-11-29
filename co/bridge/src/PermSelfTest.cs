using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的权限部分：只测纯逻辑（登记表覆盖、功能 id 判断、数据权限判断、SQL 条件与参数顺序），不连库。
    internal static class PermSelfTest
    {
        public static void Run()
        {
            CheckRegistry();
            CheckFuncs();
            CheckIds();
            CheckAllow();
            CheckVoucher();
            CheckSql();
            CheckHold();
            CheckCacheKey();
            CheckHooks();
            CheckPair();
            // 权限快照、权限评估（PermSnapshotSelfTest）。
            PermSnapshotSelfTest.Run();
            // 权限快照缓存的过期秒数配置（PermCacheSelfTest）。
            PermCacheSelfTest.Run();
            // 字段权限（PermColumnSelfTest）。
            PermColumnSelfTest.Run();
            PermReadSelfTest.Run();
            // 读权限收紧：凭证按科目整张过滤、水位不给金额、按部门过滤、幂等查询按操作员（ReadLeakSelfTest）。
            ReadLeakSelfTest.Run();
        }

        // 两列主键档案的编码拆分：按第一个冒号拆成两段，缺段或超长 400。
        static void CheckPair()
        {
            ArcPair pair = ArcPair.Of(ArcKind.Find("customer_inventory"));
            string[] parts = pair.Split("C01:05:A", "code");
            Expect("pair split", parts[0] == "C01" && parts[1] == "05:A");
            Expect("pair single", ArcPair.Of(ArcKind.Find("position")) == null);
            ExpectBad("pair no colon", pair, "C01");
            ExpectBad("pair empty second", pair, "C01:");
            CheckInvoicePair();
            CheckAgreementKind();
        }

        // 客户开票单位：两段都是客户编码，只读，没有 rowversion，开票单位也按客户权限判断。
        static void CheckInvoicePair()
        {
            ArcKind invoice = ArcKind.Find("customer_invoice_company");
            ArcPair pair = ArcPair.Of(invoice);
            string[] ends = pair.Split("C01:C02", "code");
            Expect("invoice pair", ends[0] == "C01" && ends[1] == "C02");
            Expect("invoice kind", invoice.ReadOnly && invoice.RoRead && invoice.Ts == null && invoice.CodeMax == 41);
            Expect("invoice perm", pair.Obj1 == PermObj.Customer && pair.Obj2 == PermObj.Customer);
            ExpectBad("invoice pair long first", pair, new string('C', 21) + ":C02");
        }

        // 收付款协议：单列主键，可写（受控 SQL），get、list 按表列名返回，编码最长 10，rowversion 列叫 ufts。
        static void CheckAgreementKind()
        {
            ArcKind agreement = ArcKind.Find("pay_agreement");
            Expect("agreement kind", agreement != null && !agreement.ReadOnly && agreement.RoRead && agreement.CodeMax == 10);
            Expect("agreement single", ArcPair.Of(agreement) == null && agreement.Table == "AA_Agreement");
            Expect("agreement cols", agreement.Key == "cCode" && agreement.NameCol == "cName");
            Expect("agreement ts", agreement.Ts == "ufts" && agreement.CodeMax == ArcAgreement.CodeMax);
        }

        static void ExpectBad(string name, ArcPair pair, string code)
        {
            try
            {
                pair.Split(code, "code");
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400);
                return;
            }
            throw new InvalidOperationException("perm " + name);
        }

        // 数据权限挂钩：单张读取的探测 SQL（参数顺序）、档案编码判断。
        static void CheckHooks()
        {
            PermContext p = Controlled();
            List<object> ps = new List<object>();
            string sql = PermHook.ProbeSql(Kinds.Find("transfer"), 7, p, PermRegistry.ForKey("voucher:transfer"), ps);
            Expect("probe head", sql.StartsWith("SELECT TOP 1 1 AS x FROM TransVouch h WHERE h.ID=? AND h.cOWhCode IN (?)"
                + " AND h.cIWhCode IN (?) AND (NOT EXISTS (SELECT 1 FROM TransVouchs pd WHERE pd.ID=h.ID)", StringComparison.Ordinal));
            Expect("probe args", ps.Count == 3 && (int)ps[0] == 7 && (string)ps[1] == "01" && (string)ps[2] == "01");
            Expect("probe body empty set", sql.EndsWith(" AND 1=0))", StringComparison.Ordinal));
            PermRule project = PermRegistry.ForKey("archive:project");
            Expect("archive item", PermHook.ArchiveOk(null, p, project, "00:P1") && !PermHook.ArchiveOk(null, p, project, "01:P1"));
            PermRule wh = PermRegistry.ForKey("archive:warehouse");
            Expect("archive code", PermHook.ArchiveOk(null, p, wh, "01") && !PermHook.ArchiveOk(null, p, wh, "02"));
            Expect("archive off", PermHook.ArchiveOk(null, p, PermRegistry.ForKey("archive:customer"), "C9"));
        }

        // 每个单据类型、档案、报表都有规则；写路由不算读路由。
        static void CheckRegistry()
        {
            List<string> missing = MissingRules();
            Expect("rule missing: " + string.Join(", ", missing.ToArray()), missing.Count == 0);
            CheckGlRules();
            CheckReadRoutes();
        }

        // 凭证查询、复制凭证的规则（CheckRegistry 拆出）。
        static void CheckGlRules()
        {
            Expect("rule gl", PermRegistry.ForKey("gl") != null && PermRegistry.ForKey("stock") != null);
            // 凭证查询按科目过滤（整张凭证，PermObj.Gl）；科目档案仍不按科目过滤。
            PermObj[] gl = PermRegistry.ForKey("gl").Objs;
            Expect("gl account filter", gl.Length == 1 && gl[0].Mode == PermObj.GlLines && gl[0].Obj == PermObj.Account
                && PermRegistry.ForKey("archive:account").Objs.Length == 0);
            // 复制凭证：GL0213，数据权限同凭证查询；放行 GL0201 不连带 GL0213。
            PermRule copy = PermRegistry.ForKey(GlCopyReq.RuleKey);
            Expect("gl copy rule", copy != null && copy.Auths.Length == 1 && copy.Auths[0] == "GL0213"
                && copy.Objs.Length == 1 && copy.Objs[0].Mode == PermObj.GlLines && copy.Objs[0].Obj == PermObj.Account);
            CheckGlCashFlowRule();
            CheckGlNetRules();
        }

        // 凭证整理 GL0202（单独的规则键，不是删除；没有数据权限）、总账选项修改 GL010802（放行查询 GL010801 不连带）。
        static void CheckGlNetRules()
        {
            PermRule compact = PermRegistry.ForKey(GlCompactReq.Rule);
            PermRule options = PermRegistry.ForKey(GlOptionsReq.Rule);
            Expect("gl compact rule", compact != null && compact.Auths.Length == 1 && compact.Objs.Length == 0
                && GlCompactReq.Rule != "write:gl:delete");
            Expect("gl options rule", options != null && options.Auths.Length == 1 && options.Objs.Length == 0);
            Pins("gl compact", GlCompactReq.Rule, "GL0202", "GL0201");
            Pins("gl options", GlOptionsReq.Rule, "GL010802", "GL010801");
            // 汇兑损益结转（PermSelfTestGlFx）。
            PermSelfTestGlFx.Run();
        }

        // 现金流量录入：GL0077，数据权限同凭证查询；放行填制 GL0201 不连带 GL0077。
        static void CheckGlCashFlowRule()
        {
            PermRule cf = PermRegistry.ForKey(GlCashFlowReq.RuleKey);
            Expect("gl cash flow rule", cf != null && cf.Auths.Length == 1 && cf.Objs.Length == 1
                && cf.Objs[0].Mode == PermObj.GlLines && cf.Objs[0].Obj == PermObj.Account);
            Pins("gl cash flow", GlCashFlowReq.RuleKey, "GL0077", "GL0201");
        }

        // 读路由判定：写路由、登录检查不算读路由（CheckRegistry 拆出）。
        static void CheckReadRoutes()
        {
            Expect("read list", PermRegistry.IsRead(Requests.ListPath) && PermRegistry.IsRead(Requests.GlRoot + "load"));
            Expect("write skipped", !PermRegistry.IsRead("/u8co/v1/vouchers/create") && !PermRegistry.IsRead(Requests.GlRoot + "create"));
            Expect("login skipped", !PermRegistry.IsRead("/u8co/v1/login-check") && !PermRegistry.IsRead("/u8co/v1/meta"));
            // 通用报表：路由闸门只要登录，逐张报表的查询功能号（前缀 + _01）在 UapAuth 里查（UapSelfTest 钉住）。
            UapSelfTest.CheckGate();
        }

        // 没有规则的单据类型、档案、报表，一次全部列出。
        static List<string> MissingRules()
        {
            List<string> missing = new List<string>();
            foreach (VoucherKind kind in Kinds.All())
            {
                Need(missing, "voucher:" + kind.Name);
            }
            foreach (ArcKind arc in ArcKind.List())
            {
                Need(missing, "archive:" + arc.Name);
            }
            for (int i = 0; i < Reports.Names.Length; i++)
            {
                string name = Reports.Names[i];
                if (PermRegistry.ForKey("report:" + name) == null)
                {
                    // 分两条规则的报表：应收 / 应付，或来料 / 产品（PermRegistry.KeySuffixes）。
                    string[] suffixes = PermRegistry.KeySuffixes(name);
                    for (int j = 0; j < suffixes.Length; j++)
                    {
                        Need(missing, "report:" + name + ":" + suffixes[j]);
                    }
                }
            }
            return missing;
        }

        static void Need(List<string> missing, string key)
        {
            if (PermRegistry.ForKey(key) == null)
            {
                missing.Add(key);
            }
        }

        static void CheckFuncs()
        {
            PermContext p = Ctx();
            p.Funcs.Add("GL0202");
            Expect("has exact", p.Has("gl0202") && !p.Has("GL02"));
            Expect("has prefix", p.Has("GL%") && !p.Has("SA%"));
            Expect("has any", p.HasAny(new string[] { "SA03010104", "GL0202" }) && !p.HasAny(new string[] { "SA03010104" }));
            Expect("empty auths", p.HasAny(new string[0]));
            p.Supervisor = true;
            Expect("supervisor", p.Has("SA03010104") && !p.Controls(PermObj.Warehouse));
        }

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
            Expect("change objs", SameObjs("dispatch") && SameObjs("sale_order") && SameObjs("purchase_order"));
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

        static void Pins(string name, string key, string good, string bad)
        {
            PermRule rule = PermRegistry.ForKey(key);
            PermContext yes = Ctx();
            yes.Funcs.Add(good);
            PermContext no = Ctx();
            no.Funcs.Add(bad);
            Expect("ids " + name, rule != null && yes.HasAny(rule.Auths) && !no.HasAny(rule.Auths));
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
        }

        static void CheckAllow()
        {
            PermContext p = Controlled();
            Expect("switch off", p.Allow(PermObj.Customer, "C9"));
            Expect("allowed", p.Allow(PermObj.Warehouse, " 01 ") && !p.Allow(PermObj.Warehouse, "02"));
            Expect("blank denied", !p.Allow(PermObj.Warehouse, " "));
            Expect("empty set denies", !p.Allow(PermObj.Inventory, "A"));
            Expect("item pair", p.AllowItem("00", "P1") && !p.AllowItem("01", "P1"));
            p.DataAdmin.Add(PermObj.Warehouse);
            Expect("data admin", p.Allow(PermObj.Warehouse, "02"));
        }

        static void CheckVoucher()
        {
            PermContext p = Controlled();
            p.On.Remove(PermObj.Inventory);
            PermRule rule = new PermRule("t", "测试", new string[0], new PermObj[]
            {
                PermObj.H(PermObj.Warehouse, "cWhCode"),
                PermObj.B(PermObj.Account, "L", "ID", "ID", "ccode")
            });
            p.On.Add(PermObj.Account);
            p.Codes[PermObj.Account] = Set("1001");
            Expect("account needs gl option", !p.Controls(PermObj.Account));
            p.GlSubjCtl = true;
            Expect("account gl option", p.Controls(PermObj.Account));
            List<object> lines = new List<object> { Row("ccode", "2202"), Row("ccode", "1001") };
            PermCheck.CheckVoucher(p, rule, Row("cwhcode", "01"), lines);
            PermCheck.CheckVoucher(p, rule, Row("cWhCode", "01"), new List<object>());
            ExpectDenied("head denied", p, rule, Row("cWhCode", "02"), lines);
            ExpectDenied("head blank", p, rule, Row("cWhCode", ""), lines);
            ExpectDenied("no line", p, rule, Row("cWhCode", "01"), new List<object> { Row("ccode", "2202") });
            PermObj opt = PermObj.Opt(PermObj.Warehouse, "cWhCode");
            Expect("optional blank", PermCheck.RowOk(p, opt, Row("cWhCode", "")) && !PermCheck.RowOk(p, opt, Row("cWhCode", "02")));
        }

        static void CheckSql()
        {
            PermContext p = Controlled();
            StringBuilder sb = new StringBuilder();
            List<object> ps = new List<object>();
            PermSql.AppendCode(sb, ps, p, PermObj.Customer, "h.cCusCode", false);
            Expect("sql off", sb.Length == 0 && ps.Count == 0);
            PermSql.AppendCode(sb, ps, p, PermObj.Warehouse, "h.cWhCode", false);
            Expect("sql in", sb.ToString() == " AND h.cWhCode IN (?)" && ps.Count == 1 && (string)ps[0] == "01");
            sb.Length = 0;
            PermSql.AppendCode(sb, ps, p, PermObj.Inventory, "h.cInvCode", true);
            Expect("sql empty", sb.ToString() == " AND (NULLIF(LTRIM(RTRIM(h.cInvCode)), N'') IS NULL OR 1=0)");
            sb.Length = 0;
            ps.Clear();
            PermSql.AppendBody(sb, ps, p, PermObj.B(PermObj.Warehouse, "DispatchLists", "DLID", "DLID", "cWhCode"), "h.DLID");
            Expect("sql body", sb.ToString().StartsWith(" AND (NOT EXISTS (SELECT 1 FROM DispatchLists pd WHERE pd.DLID=h.DLID)",
                StringComparison.Ordinal) && ps.Count == 1);
        }

        // 授权超过 MaxInline 个：改用 AA_HoldAuth 实时条件，角色按参数传。
        static void CheckHold()
        {
            PermContext p = Controlled();
            StringBuilder sb = new StringBuilder();
            List<object> ps = new List<object>();
            HashSet<string> many = Set();
            for (int i = 0; i <= PermSql.MaxInline; i++)
            {
                many.Add("W" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            p.Codes[PermObj.Warehouse] = many;
            PermSql.AppendCode(sb, ps, p, PermObj.Warehouse, "h.cWhCode", false);
            Expect("sql hold", ps.Count == 2 && (string)ps[0] == PermObj.Warehouse && (string)ps[1] == "U1"
                && sb.ToString().EndsWith("AND ((pa.isUserGroup=0 AND pa.cUserId=?)) AND pa.cACCode=h.cWhCode)", StringComparison.Ordinal));
            sb.Length = 0;
            ps.Clear();
            p.Roles.Add("R1");
            PermSql.AppendCode(sb, ps, p, PermObj.Warehouse, "h.cWhCode", false);
            Expect("sql hold roles", ps.Count == 3 && (string)ps[2] == "R1"
                && sb.ToString().Contains(" OR (pa.isUserGroup=1 AND pa.cUserId IN (?)))"));
        }

        static void CheckCacheKey()
        {
            Expect("cache key case", PermCache.KeyOf("999", 2026, 2026, "op001") == PermCache.KeyOf("999", 2026, 2026, "OP001"));
            Expect("cache key year", PermCache.KeyOf("999", 2026, 2026, "op001") != PermCache.KeyOf("999", 2025, 2026, "op001"));
        }

        static PermContext Ctx()
        {
            PermContext p = new PermContext();
            p.Acc = "999";
            p.Operator = "U1";
            p.Year = 2024;
            p.DateYear = 2024;
            p.AcctYear = 2024;
            return p;
        }

        // 仓库、存货、项目的开关打开：仓库只给 01，存货一个都没给，项目给 00/P1。
        static PermContext Controlled()
        {
            PermContext p = Ctx();
            p.On.Add(PermObj.Warehouse);
            p.On.Add(PermObj.Inventory);
            p.On.Add(PermObj.Item);
            p.Codes[PermObj.Warehouse] = Set("01");
            p.Codes[PermObj.Item] = Set("00" + PermContext.PairSep + "P1");
            return p;
        }

        static HashSet<string> Set(params string[] codes)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < codes.Length; i++)
            {
                set.Add(codes[i]);
            }
            return set;
        }

        static Dictionary<string, object> Row(string key, string value)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row[key] = value;
            return row;
        }

        static void ExpectDenied(string name, PermContext p, PermRule rule, Dictionary<string, object> head, List<object> lines)
        {
            try
            {
                PermCheck.CheckVoucher(p, rule, head, lines);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 403);
                return;
            }
            throw new InvalidOperationException("perm " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("perm " + name);
            }
        }
    }
}
