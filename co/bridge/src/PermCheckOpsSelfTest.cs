using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest：写入操作的功能权限登记（WritePermCatalog）、桥检查的写入规则（PermRegistryDocWrite）、
    // 权限自检接口（PermCheckOps）的参数、判断和响应。不连库。
    internal static class PermCheckOpsSelfTest
    {
        public static void Run()
        {
            CheckDocRules();
            CheckOpenable();
            CheckKinds();
            CheckParse();
            CheckGroups();
            CheckBadCatalog();
            CheckAsk();
            CheckBody();
            CheckSwitch();
            CheckTitles();
            CheckSql();
        }

        // 规则键 → 功能 id 与 403 文案里的名称。
        static void CheckDocRules()
        {
            Rule(PermRegistry.GlKeyOf("create"), "GL0201", "填制凭证");
            Rule(PermRegistry.GlKeyOf("void"), "GL0201", "填制凭证");
            Rule(PermRegistry.GlKeyOf("reverse"), "GL0201", "填制凭证");
            Rule(PermRegistry.GlKeyOf("delete"), "GL0202", "凭证整理");
            Rule(PermRegistry.GlKeyOf("unsign"), "GL0203", "出纳签字");
            Rule(PermRegistry.GlKeyOf("unverify"), "GL0204", "审核凭证");
            Rule(PermRegistry.DocKey("position_adjust", "create"), "ST010806", "货位调整单录入");
            Rule(PermRegistry.DocKey("position_adjust", "update"), "ST010806", "货位调整单修改");
            Rule(PermRegistry.DocKey("position_adjust", "delete"), "ST010806", "货位调整单删除");
            Rule(PermRegistry.DocKey("position_adjust", "verify"), "ST010802", "货位调整单审核");
            Rule(PermRegistry.DocKey("position_adjust", "unverify"), "ST010803", "货位调整单弃审");
            Rule(PermRegistry.DocKey("sale_return_apply", "create"), "SA03250101", "退货申请单录入");
            Rule(PermRegistry.DocKey("sale_return_apply", "update"), "SA03250101", "退货申请单修改");
            Rule(PermRegistry.DocKey("sale_return_apply", "delete"), "SA03250110", "退货申请单删除");
            Rule(PermRegistry.DocKey("sale_return_apply", "verify"), "SA03250102", "退货申请单审核");
            Rule(PermRegistry.DocKey("sale_return_apply", "unverify"), "SA03250103", "退货申请单弃审");
            Rule(PermRegistry.DocKey("sale_quote", "create"), "SA03000102", "销售报价单录入");
            Rule(PermRegistry.DocKey("sale_quote", "delete"), "SA03000108", "销售报价单删除");
            Rule(PermRegistry.DocKey("sale_quote", "verify"), "SA03000103", "销售报价单审核");
            Rule(PermRegistry.DocKey("sale_quote", "unverify"), "SA03000111", "销售报价单弃审");
            Rule(PermRegistry.DocGenKey("sale_return", "sale_return_apply"), "SA03020218", "退货单参照退货申请单");
            Rule(PermRegistry.DocGenKey("sale_order", "sale_quote"), "SA03010124", "销售订单参照报价单");
            Rule(ArcGuard.RuleKey("project", "delete"), "AS029,AS029M", "项目档案维护");
        }

        static void Rule(string key, string auths, string title)
        {
            PermRule rule = PermRegistry.ForKey(key);
            Expect("rule " + key, rule != null && string.Join(",", rule.Auths) == auths && rule.Title == title && rule.Objs.Length == 0);
        }

        // 每个可开放的写入操作都有登记行（可以是写明原因的未登记），登记的编号都在写入操作目录里。
        static void CheckOpenable()
        {
            foreach (string id in WriteOperations.Ids())
            {
                ListedIf(WriteOperations.Openable(id), id);
            }
            foreach (string id in WritePermCatalog.Ids())
            {
                Expect("write operation " + id, WriteOperations.Listed(id));
            }
        }

        // 每种单据的新增、修改、删除、生单都有登记行。
        static void CheckKinds()
        {
            foreach (VoucherKind kind in Kinds.All())
            {
                ListedIf(kind.Creatable, "vouchers/create:" + kind.Name);
                ListedIf(kind.Updatable, "vouchers/update:" + kind.Name);
                ListedIf(kind.Deletable, "vouchers/delete:" + kind.Name);
                foreach (string source in kind.Sources ?? new string[0])
                {
                    Listed("vouchers/generate:" + kind.Name + "<-" + source);
                }
            }
        }

        static void ListedIf(bool on, string id)
        {
            if (on)
            {
                Listed(id);
            }
        }

        static void Listed(string id)
        {
            Expect("catalog row " + id, WritePermCatalog.Listed(id));
        }

        // 组之间是「且」、组内是「或」；多权限操作、连带读取都在一行里。
        static void CheckParse()
        {
            Groups("vouchers/create:sale_order", "u8:SA03010101");
            Groups("vouchers/generate:dispatch<-sale_order", "u8:SA03020101");
            Groups("vouchers/generate:sale_out<-sale_return", "bridge:SA03020204,SA03020301;u8:ASM0202");
            Groups("vouchers/verify#arap_verify:sale_invoice", "bridge:AR050104");
            Groups("vouchers/close#close:sale_order", "bridge:SA03010102");
            Groups("vouchers/tax_fix:sale_invoice", "bridge:SA03030202;bridge:SA03030302");
            Groups("vouchers/verify#verify:sale_invoice", "u8:SA03030203;u8:SA03030303");
            Groups("vouchers/generate:purchase_invoice<-purchase_in", "u8:PU04300102;u8:PU04300202;u8:PU04300402;u8:PU04300502"
                + ";u8:PU04300113;u8:PU04300213;u8:PU04300413;u8:PU04300513");
            Groups("vouchers/generate:purchase_in<-purchase_order", "u8:ASM0102;u8:ST02300101,ST01230101");
            Groups("vouchers/update:sale_order", "u8:SA03010101");
            Groups("vouchers/verify#verify:production_order", "u8:MO02001RLS,MO03001RLS");
            const string components = "vouchers/update:production_order+components";
            const string rights = "bridge:MO02001M;bridge:MO02001IM,MO03001IM;bridge:MO03002IM;bridge:MO03002M";
            Groups(components, rights);
            Groups("vouchers/update:production_order+allocations", rights);
            Groups("vouchers/update:production_order", "bridge:MO02001M;bridge:MO03002M");
            string subtypes = string.Join(",", Array.ConvertAll(WritePermCatalog.Of(components), delegate(PermNeed n) { return n.Subtype ?? ""; }));
            Expect("catalog subtypes " + subtypes, subtypes == ",未审核订单,已审核订单,已审核订单");
            Groups("gl/vouchers/copy", "bridge:GL0213;bridge:GL0201");
            Groups("gl/transfer/fx", "bridge:GL1508;bridge:GL0201");
            Groups("arap/writeoff:ar_receipt", "bridge:AR050201,AR0503");
            Groups("workflow/approve:qm_incoming_check", "");
            Groups("vouchers/create:no_such_kind", "");
            // 限额领料单的这几项操作另要读取权限（StockLimit.Permit）。
            Groups("vouchers/update:limit_issue", "bridge:ST010701;u8:ST010702");
            Groups("vouchers/delete:limit_issue", "bridge:ST010701;u8:ST010711");
            Groups("vouchers/verify#verify:limit_issue", "bridge:ST010701;u8:ST010708");
            Groups("vouchers/generate:material_out<-limit_issue", "bridge:ST010701;u8:ST010705;u8:ST010704");
            foreach (string action in new string[] { "close", "open" })
            {
                PermNeed[] needs = WritePermCatalog.Of("vouchers/close#" + action + ":limit_issue");
                Expect("limit " + action, needs.Length == 2 && needs[0].Any[0] == "ST010701");
            }
        }

        static void Groups(string id, string expected)
        {
            PermNeed[] needs = WritePermCatalog.Of(id);
            string got = string.Join(";", Array.ConvertAll(needs,
                delegate(PermNeed n) { return n.Source + ":" + string.Join(",", n.Any); }));
            Expect("catalog groups " + id + " = " + got, got == expected);
        }

        static void CheckGroups()
        {
            PermNeed[] copy = WritePermCatalog.Of("gl/vouchers/copy");
            PermContext p = new PermContext();
            Expect("missing both", WritePermCatalog.Missing(p, copy).Count == 2);
            p.Funcs.Add("GL0213");
            List<PermNeed> left = WritePermCatalog.Missing(p, copy);
            Expect("missing one", left.Count == 1 && left[0].Any[0] == "GL0201");
            p.Funcs.Add("GL0201");
            Expect("missing none", WritePermCatalog.Missing(p, copy).Count == 0);
            PermContext any = new PermContext();
            any.Funcs.Add("AR0503");
            Expect("any of", WritePermCatalog.Missing(any, WritePermCatalog.Of("arap/writeoff:ar_receipt")).Count == 0);
            CheckSubtypes();
        }

        // 分子类型的操作：有一种子类型齐全就不算缺；一种都不齐时列出各子类型缺的。
        static void CheckSubtypes()
        {
            PermNeed[] needs = WritePermCatalog.Of("vouchers/generate:purchase_invoice<-purchase_in");
            PermContext p = new PermContext();
            Expect("subtype none", WritePermCatalog.Missing(p, needs).Count == 8);
            p.Funcs.Add("PU04300102");
            Expect("subtype half", WritePermCatalog.Missing(p, needs).Count == 7);
            p.Funcs.Add("PU04300113");
            Expect("subtype complete", WritePermCatalog.Missing(p, needs).Count == 0);
            // 不分子类型的组照样都要有。
            PermContext edit = new PermContext();
            edit.Funcs.Add("MO02001IM");
            List<PermNeed> left = WritePermCatalog.Missing(edit, WritePermCatalog.Of("vouchers/update:production_order+components"));
            Expect("subtype common", left.Count == 1 && left[0].Any[0] == "MO02001M");
        }

        static void CheckBadCatalog()
        {
            const string head = "{\"schema\":\"u8co.write-perm-catalog\",\"version\":1,\"operations\":[";
            Expect("catalog ok", WritePermCatalog.Parse(head + "{\"id\":\"a\",\"undeclared\":\"x\"}]}").Count == 1);
            Broken("no reason", head + "{\"id\":\"a\"}]}");
            Broken("dup", head + "{\"id\":\"a\",\"undeclared\":\"x\"},{\"id\":\"a\",\"undeclared\":\"x\"}]}");
            Broken("no rule", head + "{\"id\":\"a\",\"bridge\":[[\"write:none\"]]}]}");
            Broken("no from", head + "{\"id\":\"a\",\"u8\":[{\"any\":[\"SA01\"]}]}]}");
            Broken("bad code", head + "{\"id\":\"a\",\"u8\":[{\"any\":[\"sa'1\"],\"from\":\"f b\"}]}]}");
            Broken("subtype", head + "{\"id\":\"a\",\"u8\":[{\"any\":[\"SA01\"],\"from\":\"f b\",\"subtype\":\"\"}]}]}");
            Broken("version", head.Replace(":1,", ":2,") + "]}");
        }

        static void Broken(string name, string json)
        {
            try
            {
                WritePermCatalog.Parse(json);
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException("perm ops catalog " + name);
        }

        static void CheckAsk()
        {
            PermOpsAsk ask = PermCheckOps.Parse(Map("\"accounts\":[\"801\"],\"operators\":[\"op001\",\"op001\"],\"operations\":[\"gl/options\"]"), 2026);
            Expect("ask", ask.Year == 2026 && ask.Accounts.Length == 1 && ask.Operators.Length == 1 && ask.Operations[0] == "gl/options");
            Expect("ask year", PermCheckOps.Parse(
                Map("\"year\":\"2025\",\"accounts\":[\"801\"],\"operators\":[\"op001\"],\"operations\":[\"x\"]"), 2026).Year == 2025);
            Refused("year", "\"year\":\"x\",\"accounts\":[\"801\"],\"operators\":[\"op001\"],\"operations\":[\"x\"]");
            Refused("accounts", "\"operators\":[\"op001\"],\"operations\":[\"x\"]");
            Refused("accounts.0", "\"accounts\":[\"80\"],\"operators\":[\"op001\"],\"operations\":[\"x\"]");
            Refused("operators.0", "\"accounts\":[\"801\"],\"operators\":[\"a;b\"],\"operations\":[\"x\"]");
            Refused("operations", "\"accounts\":[\"801\"],\"operators\":[\"op001\"],\"operations\":[]");
            Refused("operations", "\"accounts\":[\"801\"],\"operators\":" + Many(14) + ",\"operations\":" + Many(600));
            Expect("ask at limit", PermCheckOps.Parse(
                Map("\"accounts\":[\"801\"],\"operators\":" + Many(16) + ",\"operations\":" + Many(500)), 2026).Operations.Length == 500);
            Refused("password", "\"accounts\":[\"801\"],\"operators\":[\"op001\"],\"operations\":[\"x\"],\"password\":\"p\"");
        }

        // n 个不同编码的 JSON 数组。
        static string Many(int n)
        {
            List<string> items = new List<string>();
            for (int i = 0; i < n; i++)
            {
                items.Add("\"x" + i.ToString() + "\"");
            }
            return "[" + string.Join(",", items) + "]";
        }

        static Dictionary<string, object> Map(string inner)
        {
            return Json.Parse(System.Text.Encoding.UTF8.GetBytes("{" + inner + "}"));
        }

        static void Refused(string field, string inner)
        {
            try
            {
                PermCheckOps.Parse(Map(inner), 2026);
            }
            catch (BridgeException ex)
            {
                Expect("ask refused " + field, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("perm ops ask " + field);
        }

        // 操作员只列缺权限的操作，主管、停用操作员不列；未登记的操作每个账套列一次。
        static void CheckBody()
        {
            PermOpsAsk ask = new PermOpsAsk();
            ask.Year = 2026;
            ask.Accounts = new string[] { "801" };
            ask.Operators = new string[] { "op001", "op002", "op003" };
            ask.Operations = new string[] { "gl/options", "gl/vouchers/create", "workflow/approve:qm_incoming_check" };
            PermContext part = new PermContext();
            part.Funcs.Add("GL0201");
            PermContext sup = new PermContext();
            sup.Supervisor = true;
            Dictionary<string, List<PermOpsUser>> found = new Dictionary<string, List<PermOpsUser>>();
            found["801"] = new List<PermOpsUser> { User("op001", "active", part), User("op002", "active", sup), User("op003", "disabled", null) };
            List<string> codes = PermCheckOps.MissingCodes(ask, found);
            Expect("codes", codes.Count == 1 && codes[0] == "GL010802");
            Dictionary<string, string> titles = new Dictionary<string, string>();
            titles["GL010802"] = "选项编辑";
            string text = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(PermCheckOps.Body(ask, found, titles));
            Expect("body " + text, text == "{\"ok\":true,\"year\":2026,\"accounts\":[{\"acc\":\"801\",\"operators\":["
                + "{\"operator\":\"op001\",\"user\":\"active\",\"supervisor\":false,\"operations\":["
                + "{\"id\":\"gl/options\",\"missing\":[{\"any_of\":[{\"code\":\"GL010802\",\"title\":\"选项编辑\"}],\"source\":\"bridge\"}]}]},"
                + "{\"operator\":\"op002\",\"user\":\"active\",\"supervisor\":true,\"operations\":[]},"
                + "{\"operator\":\"op003\",\"user\":\"disabled\",\"supervisor\":false,\"operations\":[]}],"
                + "\"undeclared\":[\"workflow/approve:qm_incoming_check\"]}]}");
        }

        // 缺省关闭：403 feature_disabled；写 true 才开放，写别的类型启动失败。
        static void CheckSwitch()
        {
            BridgeConfig cfg = new BridgeConfig();
            Expect("switch default off", !Enabled(cfg) && !Enabled(null));
            Dictionary<string, object> map = Map("\"permCheckOperations\":true");
            BridgeConfig.CheckKeys(map);
            ConfigRules.LoadPerm(cfg, map);
            Expect("switch on", Enabled(cfg) && PermCheckOps.Describe(cfg).EndsWith("true"));
            ConfigRules.LoadPerm(cfg, Map("\"permEvaluateOperators\":[\"op001\"]"));
            Expect("switch omitted", !Enabled(cfg) && cfg.PermEvaluateOperators.Length == 1);
            bool bad = false;
            try
            {
                ConfigRules.LoadPerm(cfg, Map("\"permCheckOperations\":\"true\""));
            }
            catch (InvalidOperationException)
            {
                bad = true;
            }
            Expect("switch type", bad);
        }

        static bool Enabled(BridgeConfig cfg)
        {
            try
            {
                PermCheckOps.RequireEnabled(cfg);
                return true;
            }
            catch (BridgeException ex)
            {
                Expect("switch refusal", ex.Status == 403 && ex.Code == TestAccountGate.FeatureCode);
                return false;
            }
        }

        // 按子类型分开的权限，名称写明子类型。
        static void CheckTitles()
        {
            PermNeed[] needs = WritePermCatalog.Of("vouchers/verify#verify:sale_invoice");
            Dictionary<string, string> titles = new Dictionary<string, string>();
            Expect("title without u8 name", PermCheckOps.TitleOf(needs[1], "SA03030303", titles) == "普通发票");
            titles["SA03030203"] = "复核";
            titles["SA03030303"] = "普通发票复核";
            Expect("title subtype", PermCheckOps.TitleOf(needs[0], "SA03030203", titles) == "专用发票：复核");
            Expect("title not repeated", PermCheckOps.TitleOf(needs[1], "SA03030303", titles) == "普通发票复核");
            PermNeed plain = WritePermCatalog.Of("gl/options")[0];
            Expect("title none", PermCheckOps.TitleOf(plain, "GL010802", new Dictionary<string, string>()) == null);
        }

        static PermOpsUser User(string code, string state, PermContext perm)
        {
            PermOpsUser user = new PermOpsUser();
            user.Operator = code;
            user.State = state;
            user.Perm = perm;
            return user;
        }

        static void CheckSql()
        {
            Expect("named", PermFuncLoad.Named("a=? AND b IN (?, ?)") == "a=@p0 AND b IN (@p1, @p2)");
            string func = PermFuncLoad.Named(PermLoad.FuncSql);
            Expect("named func", func.IndexOf('?') < 0 && func.Contains("h.cAcc_Id=@p0") && func.Contains("h.iYear IN (@p1, @p2)"));
            Expect("state", PermFuncLoad.StateOf(null) == "missing" && PermFuncLoad.StateOf("0 ") == "active" && PermFuncLoad.StateOf("1") == "disabled");
            Expect("year or", PermLoad.YearOr("2024", 2026) == 2024 && PermLoad.YearOr("", 2026) == 2026 && PermLoad.YearOr(null, 2026) == 2026);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("perm ops " + name);
            }
        }
    }
}
