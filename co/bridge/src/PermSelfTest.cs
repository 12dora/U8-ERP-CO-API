using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的权限部分：只测纯逻辑（登记表覆盖、功能 id 判断、数据权限判断、SQL 条件与参数顺序），不连库。
    internal static partial class PermSelfTest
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
            // 物理列与响应通用键名的对应（PermColumnKeysSelfTest）。
            PermColumnKeysSelfTest.Run();
            PermFilterSelfTest.Run();
            PermReadSelfTest.Run();
            // 按分类授权的对象（存货、客户、供应商）：展开与实时条件（PermClassSelfTest）。
            PermClassSelfTest.Run();
            // 读权限收紧：凭证按科目整张过滤、水位不给金额、按部门过滤、幂等查询按操作员（ReadLeakSelfTest）。
            ReadLeakSelfTest.Run();
            // 年度窗口：账套主管、功能权限、档案范围按年度库启用年度与请求年度（PermYearSelfTest）。
            PermYearSelfTest.Run();
            // 模块数据权限选项：选项表、按模块门控、登记表完整性、缓存键与快照指纹（PermModuleOptionsSelfTest）。
            PermModuleOptionsSelfTest.Run();
            // 写入操作的功能权限登记与自检接口（PermCheckOpsSelfTest）。
            PermCheckOpsSelfTest.Run();
            WritePermGateSelfTest.Run();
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
            p.SetOption(PermModuleOptions.ST, PermObj.Warehouse, true);
            p.SetOption(PermModuleOptions.ST, PermObj.Inventory, true);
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
            Pins("gl transfer fx", GlFxReq.Rule, "GL1508", "GL0201");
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

        static void Pins(string name, string key, string good, string bad)
        {
            PermRule rule = PermRegistry.ForKey(key);
            PermContext yes = Ctx();
            yes.Funcs.Add(good);
            PermContext no = Ctx();
            no.Funcs.Add(bad);
            Expect("ids " + name, rule != null && yes.HasAny(rule.Auths) && !no.HasAny(rule.Auths));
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
            PermSql.AppendArchiveCode(sb, ps, p, PermObj.Customer, "h.cCusCode", false);
            Expect("sql off", sb.Length == 0 && ps.Count == 0);
            PermSql.AppendArchiveCode(sb, ps, p, PermObj.Warehouse, "h.cWhCode", false);
            Expect("sql in", sb.ToString() == " AND h.cWhCode IN (?)" && ps.Count == 1 && (string)ps[0] == "01");
            sb.Length = 0;
            PermSql.AppendArchiveCode(sb, ps, p, PermObj.Inventory, "h.cInvCode", true);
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
            PermSql.AppendArchiveCode(sb, ps, p, PermObj.Warehouse, "h.cWhCode", false);
            Expect("sql hold", ps.Count == 2 && (string)ps[0] == PermObj.Warehouse && (string)ps[1] == "U1"
                && sb.ToString().EndsWith("AND ((pa.isUserGroup=0 AND pa.cUserId=?)) AND pa.cACCode=h.cWhCode)", StringComparison.Ordinal));
            sb.Length = 0;
            ps.Clear();
            p.Roles.Add("R1");
            PermSql.AppendArchiveCode(sb, ps, p, PermObj.Warehouse, "h.cWhCode", false);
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
