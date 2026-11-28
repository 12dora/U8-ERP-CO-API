using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // --selftest 的通用报表（UAP）部分（不连库、不建 COM）：过滤定义解析、条件校验与缺省、缓存键与翻页摘要、
    // 分页与复制 SQL 文本、结果表名核对、单元格转换、登录子系统推断。护栏、权限、缓存在 UapSelfTestMore。
    internal static class UapSelfTest
    {
        // 自写样例（示例名称），不是任何账套的真实过滤定义。
        internal const string SampleXml = "<doc><filter><items>"
            + "<item name=\"dDate\" caption=\"\" commoncaption=\"日期\" reftype=\"2\" rangeinput=\"1\" mustinput=\"1\" defaultvalue=\"\"/>"
            + "<item name=\"cCusCode\" reftype=\"1\" rangeinput=\"0\" mustinput=\"0\" multselect=\"0\" defaultvalue=\"\"/>"
            + "<item name=\"iShow\" reftype=\"4\" rangeinput=\"0\" mustinput=\"0\" defaultvalue=\"2\">"
            + "<enum enumtype=\"\" expression=\"\">0{#}1{#}2{##}Sum{#}Detail{#}All</enum></item>"
            + "<item name=\"vState\" reftype=\"4\" rangeinput=\"0\" mustinput=\"0\" multselect=\"1\" defaultvalue=\"\">"
            + "<enum enumtype=\"XX.State\" expression=\"\"></enum></item>"
            + "<item name=\"dStart\" reftype=\"2\" rangeinput=\"1\" mustinput=\"0\" defaultvalue=\"1899-12-30\"/>"
            + "<item name=\"iQty\" reftype=\"3\" rangeinput=\"0\" mustinput=\"0\" defaultvalue=\"\"/>"
            + "<item name=\"dDate\" reftype=\"2\" rangeinput=\"0\"/>"
            + "</items></filter></doc>";

        internal const string SampleLang = "<doc><items><item caption=\"单据日期\" name=\"dDate\"/>"
            + "<item caption=\"客户\" name=\"cCusCode\"/>"
            + "<item caption=\"显示\" enum=\"0{#}1{#}2{##}汇总{#}明细{#}全部\" name=\"iShow\"/></items></doc>";

        public static void Run()
        {
            CheckParse();
            CheckNormalize();
            CheckRefused();
            CheckPeriod();
            CheckKeys();
            CheckSql();
            CheckCells();
            CheckSub();
            UapSelfTestMore.Run();
        }

        internal static List<UapFilterItem> Sample()
        {
            List<UapFilterItem> items = UapFilterXml.Parse(SampleXml, SampleLang);
            items[3].Options = new List<string[]> { new string[] { "A", "甲" }, new string[] { "B", "乙" } };
            return items;
        }

        static void CheckParse()
        {
            List<UapFilterItem> items = UapFilterXml.Parse(SampleXml, SampleLang);
            Expect("parse count (duplicate name dropped)", items.Count == 6);
            UapFilterItem d = items[0];
            Expect("parse date", All(d.Name == "dDate", d.Caption == "单据日期", d.Type == "date", d.Range, d.Required,
                d.Default == null, d.Options == null));
            Expect("parse caption fallback", All(items[1].Caption == "客户", items[1].Type == "ref", !items[1].Multi));
            CheckEnums(items);
            Expect("parse ole empty date", All(items[4].Default == null, UapFilterXml.DefaultOf("1899-12-01") == null,
                UapFilterXml.DefaultOf(" 1 ") == "1"));
            Expect("parse number", All(items[5].Type == "number", UapFilterXml.TypeOf(22) == "period", UapFilterXml.TypeOf(5) == "text"));
            Refuses("parse bad xml", "report_failed", delegate { UapFilterXml.Parse("<doc>", null); });
        }

        static void CheckEnums(List<UapFilterItem> items)
        {
            UapFilterItem e = items[2];
            Expect("parse inline enum", All(e.Type == "enum", e.Default == "2", e.Options != null));
            Expect("parse inline values", All(e.Options.Count == 3, e.Options[1][0] == "1", e.Options[1][1] == "明细", e.EnumType == null));
            Expect("parse enum type", All(items[3].EnumType == "XX.State", items[3].Options == null, items[3].Multi));
            Expect("inline bad", UapFilterXml.Inline("0{#}1") == null);
            Expect("inline label fallback", UapFilterXml.Inline("0{#}1{##}甲")[1][1] == "1");
        }

        static void CheckNormalize()
        {
            Dictionary<string, object> f = Filters("DDATE", new object[] { "2026-08-01", "2026-08-31" });
            f["vState"] = new object[] { "A", "B" };
            f["cCusCode"] = "C900001";
            List<UapValue> v = UapFilters.Normalize(Sample(), f);
            Expect("norm count", v.Count == 6);
            Expect("norm range", All(v[0].Key == "dDate", v[0].V1 == "2026-08-01", v[0].V2 == "2026-08-31", v[0].Range));
            Expect("norm scalar", All(v[1].V1 == "C900001", v[1].V2 == ""));
            Expect("norm default", v[2].V1 == DefaultShown());
            Expect("norm multi joined", v[3].V1 == "A,B");
            Expect("norm omitted empty", All(v[4].V1 == "", v[4].V2 == "", v[5].V1 == ""));
            Dictionary<string, object> g = Filters("dDate", "2026-08-01");
            g["iQty"] = 12.5m;
            g["vState"] = "A,B";
            List<UapValue> w = UapFilters.Normalize(Sample(), g);
            Expect("norm range scalar from", All(w[0].V1 == "2026-08-01", w[0].V2 == ""));
            Expect("norm number text", All(w[5].V1 == "12.5", w[3].V1 == "A,B"));
            Expect("value text", All(UapReq.ValueText(true) == "1", UapReq.ValueText(3) == "3", UapReq.ValueText(null) == ""));
        }

        static string DefaultShown()
        {
            if (UapConfig.ApplyXmlDefaults)
            {
                return "2";
            }
            return "";
        }

        static void CheckRefused()
        {
            List<UapFilterItem> items = Sample();
            Refuses("unknown item", "bad_filter", delegate { UapFilters.Normalize(items, Filters("nope", "1")); });
            Refuses("missing required", "missing_filter", delegate { UapFilters.Normalize(items, Filters("cCusCode", "C900001")); });
            BridgeException miss = Catch(delegate { UapFilters.Normalize(items, new Dictionary<string, object>()); });
            Expect("missing detail", miss != null && miss.Detail != null);
            Expect("missing detail fields", All((string)miss.Detail["name"] == "dDate", (string)miss.Detail["caption"] == "单据日期"));
            Dictionary<string, object> f = Filters("dDate", new object[] { "2026-08-01", "2026-08-31" });
            f["iShow"] = "9";
            Refuses("enum value", "bad_filter", delegate { UapFilters.Normalize(items, f); });
            Refuses("bad date", "bad_filter", delegate { UapFilters.Normalize(items, Filters("dDate", "2026/08/01")); });
            Refuses("range arity", "bad_filter", delegate { UapFilters.Normalize(items, Filters("dDate", new object[] { "2026-08-01" })); });
            Dictionary<string, object> g = Filters("dDate", "2026-08-01");
            g["cCusCode"] = new object[] { "C900001", "C900002" };
            Refuses("not multi", "bad_filter", delegate { UapFilters.Normalize(items, g); });
            Dictionary<string, object> h = Filters("dDate", "2026-08-01");
            h["iQty"] = "abc";
            Refuses("number", "bad_filter", delegate { UapFilters.Normalize(items, h); });
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["report"] = "SA[__]示例";
            body["filters"] = Filters("x", new object[] { new object[0] });
            Refuses("nested array", "bad_filter", delegate { UapReq.Parse(UapReq.RunName, body); });
            Dictionary<string, object> lim = new Dictionary<string, object>();
            lim["report"] = "SA[__]示例";
            lim["limit"] = 1001;
            Refuses("run limit", "bad_request", delegate { UapReq.Parse(UapReq.RunName, lim); });
            Refuses("describe report", "bad_request", delegate { UapReq.Parse(UapReq.DescribeName, new Dictionary<string, object>()); });
        }

        // 期间项（参照类型 22）：yyyyMM、yyyy-MM 不论可选值都接受（统一成 yyyyMM），月份数字仍按可选值校验。
        static void CheckPeriod()
        {
            UapFilterItem p = new UapFilterItem();
            p.Name = "iperiod";
            p.Caption = "期间";
            p.RefType = 22;
            p.Range = true;
            p.Options = new List<string[]>();
            for (int m = 1; m <= 12; m++)
            {
                string v = m.ToString(CultureInfo.InvariantCulture);
                p.Options.Add(new string[] { v, v });
            }
            List<UapFilterItem> items = new List<UapFilterItem> { p };
            List<UapValue> v1 = UapFilters.Normalize(items, Filters("iperiod", new object[] { "2026-08", 202608 }));
            Expect("period yyyymm", All(v1[0].V1 == "202608", v1[0].V2 == "202608"));
            List<UapValue> v2 = UapFilters.Normalize(items, Filters("iperiod", new object[] { "8", "8" }));
            Expect("period month", All(v2[0].V1 == "8", v2[0].V2 == "8"));
            Refuses("period bad month", "bad_filter", delegate { UapFilters.Normalize(items, Filters("iperiod", new object[] { "13", "13" })); });
            Refuses("period bad yyyymm", "bad_filter", delegate { UapFilters.Normalize(items, Filters("iperiod", new object[] { "2026-13", "2026-13" })); });
            Expect("period helper", All(UapFilters.Period("2026-08") == "202608", UapFilters.Period("202612") == "202612",
                UapFilters.Period("8") == null, UapFilters.Period("202613") == null, UapFilters.Period("2026/08") == null));
        }

        static void CheckKeys()
        {
            string[] scope = new string[] { "801", "2026", "801|2026|op001", "SA[__]示例", "v1" };
            List<UapValue> a = UapFilters.Normalize(Sample(), Filters("dDate", new object[] { "2026-08-01", "2026-08-31" }));
            Dictionary<string, object> f = Filters("DDATE", new object[] { "2026-08-01", "2026-08-31" });
            f["cCusCode"] = "";
            List<UapValue> b = UapFilters.Normalize(Sample(), f);
            Expect("cache key normalised", UapFilters.CacheKey(scope, a) == UapFilters.CacheKey(scope, b));
            string[] other = new string[] { "801", "2026", "801|2026|op002", "SA[__]示例", "v1" };
            Expect("cache key operator", UapFilters.CacheKey(scope, a) != UapFilters.CacheKey(other, a));
            List<UapValue> c = UapFilters.Normalize(Sample(), Filters("dDate", new object[] { "2026-08-01", "2026-08-30" }));
            Expect("cache key value", UapFilters.CacheKey(scope, a) != UapFilters.CacheKey(scope, c));
            Dictionary<string, object> x = Filters("dDate", new object[] { "2026-08-01", "2026-08-31" });
            x["iShow"] = 1;
            Dictionary<string, object> y = Filters("ishow", 1);
            y["DDATE"] = new object[] { "2026-08-01", "2026-08-31" };
            Expect("request key order", UapFilters.RequestKey("R", null, x) == UapFilters.RequestKey("R", null, y));
            Expect("request key mismatch", All(UapFilters.RequestKey("R", null, x) != UapFilters.RequestKey("R", "v2", x),
                UapFilters.RequestKey("R", null, x) != UapFilters.RequestKey("R", null, Filters("iShow", 1))));
            string cursor = Reports.Cursor("t", UapFilters.RequestKey("R", null, x), "200");
            string[] parts = Reports.Uncursor(cursor, 3);
            Expect("cursor round trip", All(parts[0] == "t", parts[2] == "200"));
            CheckBarePage(UapFilters.RequestKey("R", null, x));
            Refuses("cursor parts", "bad_request", delegate { Reports.Uncursor(cursor, 2); });
        }

        static void CheckSql()
        {
            string own = UapTable.NewName();
            Expect("own name", All(UapTable.IsOwn(own), !UapTable.IsOwn("tempdb..UFTmpTable1"), !UapTable.IsOwn(own + ";drop")));
            string page = UapTable.PageSql(own);
            Expect("page sql", All(page == "SELECT TOP (?) * FROM " + own + " WHERE u8co_rn > ? ORDER BY u8co_rn", Marks(page) == 2));
            Refuses("page bad name", "internal", delegate { UapTable.PageSql("tempdb..x; drop table y"); });
            string src = "tempdb..UFTmpTable60f92cc4_888d_4218_9d1e_63f82f2a444c";
            Expect("component name", All(UapEngine.IsComponentTable(src), !UapEngine.IsComponentTable("tempdb..UFTmpTable1 x"),
                !UapEngine.IsComponentTable("UFTmpTable1"), !UapEngine.IsComponentTable(null)));
            CheckCopySql(src, own);
            string cat = UapMeta.CatalogSql("801", true, true);
            Expect("catalog sql", All(cat.IndexOf("UFMeta_801..UAP_Report r", StringComparison.Ordinal) > 0, Marks(cat) == 6,
                cat.EndsWith(" ORDER BY r.ID", StringComparison.Ordinal)));
            Expect("catalog sql plain", All(Marks(UapMeta.CatalogSql("801", false, false)) == 2, Marks(UapMeta.FindSql("801", "r.ID=?")) == 1));
            string byPrefix = UapMeta.FindSql("801", UapMeta.ByPrefix);
            Expect("find by prefix", All(Marks(byPrefix) == 2, byPrefix.IndexOf("UFMeta_801..UAP_ReportView_AuthId w", StringComparison.Ordinal) > 0));
            Refuses("meta db", "bad_request", delegate { UapMeta.Db("80;"); });
            Expect("like escape", UapMeta.Escape("a_b%[c") == "a\\_b\\%\\[c");
            Expect("readonly sql", All(UapReadonly.SnapSql.IndexOf("@@DBTS", StringComparison.Ordinal) > 0, Marks(UapReadonly.SnapSql) == 0,
                Marks(UapReadonly.TableSql) == 0));
            CheckReadonly();
        }

        static void CheckCopySql(string src, string own)
        {
            Expect("select into", UapTable.SelectIntoSql(src, own).IndexOf("IDENTITY(int, 1, 1) AS u8co_rn, * INTO " + own
                + " FROM " + src, StringComparison.Ordinal) > 0);
            Expect("alter", UapTable.AlterSql(src, own).EndsWith("ALTER TABLE " + own + " ADD u8co_rn int IDENTITY(1, 1) NOT NULL",
                StringComparison.Ordinal));
            Expect("drop sql", UapTable.DropSql(own) == "IF OBJECT_ID(N'" + own + "') IS NOT NULL DROP TABLE " + own);
            Expect("index sql", UapTable.IndexSql(own) == "CREATE UNIQUE CLUSTERED INDEX u8co_rn_ix ON " + own + " (u8co_rn)");
            List<string> cols = new List<string> { "id", "数量]x" };
            string ordered = UapTable.OrderedSql(src, own, cols, "id");
            Expect("ordered copy", ordered == "SET NOCOUNT ON; SELECT TOP 0 [id]+0 AS [id], [数量]]x] INTO " + own + " FROM " + src
                + "; ALTER TABLE " + own + " ADD u8co_rn int IDENTITY(1, 1) NOT NULL; INSERT INTO " + own + " ([id], [数量]]x])"
                + " SELECT [id], [数量]]x] FROM " + src + " ORDER BY [id]");
        }

        // changed_tables：计数变了或新出现的表，排序；ok 仍只看三项合计。
        static void CheckReadonly()
        {
            UapSnap b = new UapSnap();
            b.Totals = new string[] { "10", "5", "0" };
            b.Tables["T1"] = "3";
            b.Tables["T2"] = "2";
            UapSnap a = new UapSnap();
            a.Totals = new string[] { "11", "6", "0" };
            a.Tables["T2"] = "3";
            a.Tables["T1"] = "3";
            a.Tables["A0"] = "1";
            Dictionary<string, object> r = UapReadonly.Result(b, a);
            List<object> changed = (List<object>)r["changed_tables"];
            Expect("readonly changed", All(!(bool)r["ok"], changed.Count == 2, (string)changed[0] == "A0", (string)changed[1] == "T2"));
            Expect("readonly same", (bool)UapReadonly.Result(b, b)["ok"] && UapReadonly.Changed(b.Tables, b.Tables).Count == 0);
            for (int i = 0; i < 30; i++)
            {
                a.Tables["X" + i.ToString("00", CultureInfo.InvariantCulture)] = "1";
            }
            Expect("readonly capped", UapReadonly.Changed(b.Tables, a.Tables).Count == 20);
        }

        static void CheckCells()
        {
            Expect("cell number", All((decimal)UapTable.Cell("12.50", "number") == 12.5m, UapTable.Cell("x", "number") as string == "x"));
            Expect("cell bool", All((bool)UapTable.Cell("1", "bool"), !(bool)UapTable.Cell("0", "bool")));
            Expect("cell datetime", All((string)UapTable.Cell("2026-08-01", "datetime") == "2026-08-01T00:00:00",
                (string)UapTable.Cell("2026-08-01 10:20:30", "datetime") == "2026-08-01T10:20:30"));
            Expect("cell date", (string)UapTable.Cell("2026-08-01", "date") == "2026-08-01");
            Expect("sql types", All(UapTable.TypeOf("MONEY") == "number", UapTable.TypeOf("bit") == "bool",
                UapTable.TypeOf("nvarchar") == "string", UapTable.TypeOf("smalldatetime") == "datetime", UapTable.TypeOf(null) == "string"));
            List<UapColumn> cols = new List<UapColumn>();
            cols.Add(Col("发货数量", "number"));
            cols.Add(Col("cDefine1", "string"));
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["发货数量"] = "3";
            object[] cells = UapTable.Cells(row, cols);
            Expect("cells aligned", All(cells.Length == 2, (decimal)cells[0] == 3m, cells[1] == null));
        }

        static void CheckSub()
        {
            Expect("sub of id", All(UapReq.SubOfReport("IA[__]示例") == "IA", UapReq.SubOfReport("sa040405") == null,
                UapReq.SubOfReport("a4e515e6-0000") == null, UapReq.SubOfReport("X") == null, UapReq.SubOfReport("ABC[__]x") == null));
            Expect("sub of guid", All(UapReq.SubOfReport("ed09393d-0000-0000-0000-000000000000") == null,
                UapReq.SubOfReport(null) == null));
            UapArgs a = new UapArgs();
            a.Name = UapReq.RunName;
            a.Report = "CA[__]示例";
            Expect("scarce login sa", UapReq.LoginSub(a) == "SA");
            a.Report = "IA[__]示例";
            Expect("plain login", UapReq.LoginSub(a) == "IA");
            a.Name = UapReq.DescribeName;
            Expect("describe login sa", UapReq.LoginSub(a) == "SA");
        }

        // PermSelfTest 用：读路由、路由闸门规则（只要登录）已登记，查询功能号规则钉住。
        internal static void CheckGate()
        {
            Expect("uap gate", All(PermRegistry.IsRead(UapReq.RunPath), PermRegistry.ForKey("report:" + UapReq.RunName) != null,
                PermRegistry.ForKey("report:" + UapReq.CatalogName) != null, FunctionIdPinned()));
        }

        // PermSelfTest 用：查询功能号 = 视图前缀（优先）或报表前缀 + "_01"，不用菜单号。
        internal static bool FunctionIdPinned()
        {
            UapReport r = new UapReport();
            r.Menu = "SAM040203";
            r.AuthPrefix = "SA040405";
            UapView v = new UapView();
            v.AuthPrefix = "SA040406";
            UapView none = new UapView();
            return All(UapAuth.FunctionId(r, null) == "SA040405_01", UapAuth.FunctionId(r, v) == "SA040406_01",
                UapAuth.FunctionId(r, none) == "SA040405_01");
        }

        // 只带 after 的翻页不核对条件；带了条件的要一致，verify_readonly 不参与。
        static void CheckBarePage(string key)
        {
            UapArgs bare = new UapArgs();
            bare.Filters = new Dictionary<string, object>();
            UapRun.CheckCursor(bare, key);
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["after"] = "x";
            Expect("bare page parses", UapReq.Parse(UapReq.RunName, body).Report == null);
            UapArgs same = new UapArgs();
            same.Report = "R";
            same.VerifyReadonly = true;
            same.Filters = Filters("ishow", 1);
            same.Filters["DDATE"] = new object[] { "2026-08-01", "2026-08-31" };
            UapRun.CheckCursor(same, key);
            same.Filters["iShow"] = 2;
            Refuses("cursor mismatch", "cursor_mismatch", delegate { UapRun.CheckCursor(same, key); });
        }

        // 全部为真（自检里代替 && 链，控制圈复杂度）。
        internal static bool All(params bool[] checks)
        {
            for (int i = 0; i < checks.Length; i++)
            {
                if (!checks[i])
                {
                    return false;
                }
            }
            return true;
        }

        internal static UapColumn Col(string name, string type)
        {
            UapColumn c = new UapColumn();
            c.Name = name;
            c.Type = type;
            return c;
        }

        static int Marks(string sql)
        {
            int n = 0;
            for (int i = 0; i < sql.Length; i++)
            {
                n += sql[i] == '?' ? 1 : 0;
            }
            return n;
        }

        internal static Dictionary<string, object> Filters(string key, object value)
        {
            Dictionary<string, object> f = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            f[key] = value;
            return f;
        }

        internal static BridgeException Catch(Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex;
            }
            return null;
        }

        internal static void Refuses(string name, string code, Action act)
        {
            BridgeException ex = Catch(act);
            Expect(name + " refused", ex != null && ex.Code == code);
        }

        internal static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("uap " + name);
            }
        }
    }
}
