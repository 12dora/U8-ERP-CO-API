using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的账套清单（MetaAccounts）和自定义项设置读取（MetaFieldsUserDef）部分：只测纯逻辑。
    internal static class MetaAccountsSelfTest
    {
        public static void Run()
        {
            CheckAccountsParse();
            CheckAccountsItems();
            CheckDefineParse();
            CheckDefineItems();
        }

        static void CheckAccountsParse()
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.AllowedAccounts = new string[] { "801", "802" };
            string[] asked = MetaAccounts.Parse(Map("accounts", new object[] { "802", "803", "801", "802" }));
            Expect("accounts allowed", string.Join(",", MetaAccounts.Allowed(cfg, asked)) == "801,802");
            Bad("accounts missing", new Dictionary<string, object>());
            Bad("accounts empty", Map("accounts", new object[0]));
            Bad("accounts digits", Map("accounts", new object[] { "80" }));
            Bad("accounts type", Map("accounts", "801"));
            Bad("accounts unknown", Map("acc", "801"));
            Expect("accounts sql", MetaAccounts.HeadSql(2).Contains("cAcc_Id IN (@a0,@a1)")
                && MetaAccounts.PeriodSql(1).Contains("cAcc_Id IN (@a0)"));
        }

        static void CheckAccountsItems()
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.ReadOnlyAccounts = new string[] { "802" };
            List<string[]> heads = new List<string[]>();
            heads.Add(new string[] { "801", "示例账套", "2025", "人民币" });
            heads.Add(new string[] { "802", "示例账套二", "2026", null });
            List<string[]> periods = new List<string[]>();
            periods.Add(new string[] { "801", "2025", "12", "2025-12-01", "2025-12-31" });
            periods.Add(new string[] { "801", "2026", "1", "2026-01-01", "2026-01-31" });
            periods.Add(new string[] { "801", "2026", "2", "2026-02-01", "2026-02-28" });
            List<object> items = MetaAccounts.Items(cfg, heads, periods);
            Dictionary<string, object> one = (Dictionary<string, object>)items[0];
            List<object> years = (List<object>)one["years"];
            Dictionary<string, object> second = (Dictionary<string, object>)years[1];
            Expect("accounts head", (int)one["first_year"] == 2025 && !(bool)one["read_only"] && years.Count == 2);
            Expect("accounts periods", (int)second["year"] == 2026 && ((List<object>)second["periods"]).Count == 2);
            Dictionary<string, object> two = (Dictionary<string, object>)items[1];
            Expect("accounts read only", (bool)two["read_only"] && two["currency"] == null && ((List<object>)two["years"]).Count == 0);
        }

        static void CheckDefineParse()
        {
            MetaFieldsAsk ask = MetaFieldsReq.Parse(Map("user_defines", true));
            Expect("defines", ask.UserDefines && ask.Class == null && !ask.Values);
            Dictionary<string, object> body = Map("user_defines", true);
            body["class"] = "单据头";
            body["values"] = true;
            ask = MetaFieldsReq.Parse(body);
            Expect("defines values", ask.Class == "单据头" && ask.Values);
            body["gl"] = true;
            Field("defines with gl", body, "gl");
            Field("defines class alone", Map("class", "单据头"), "class");
            Field("defines values alone", Map("values", true), "values");
            Field("defines flag", Map("user_defines", "1"), "user_defines");
            body = Map("user_defines", true);
            body["class"] = new string('类', 13);
            Field("defines class long", body, "class");
        }

        static void CheckDefineItems()
        {
            Dictionary<string, object> def = Map("id", "01");
            def["field"] = "cDefine1";
            def["len"] = 20;
            def["chk"] = true;
            List<Dictionary<string, object>> defs = new List<Dictionary<string, object>>();
            defs.Add(def);
            defs.Add(Map("id", "02"));
            Dictionary<string, object> value = Map("id", "01");
            value["v"] = "文本A";
            List<Dictionary<string, object>> values = new List<Dictionary<string, object>>();
            values.Add(value);
            List<object> items = MetaFieldsUserDef.Items(defs, values);
            Dictionary<string, object> first = (Dictionary<string, object>)items[0];
            Expect("define item", (int)first["length"] == 20 && (bool)first["check"] && first["decimals"] == null);
            Expect("define values", ((List<object>)first["values"]).Count == 1
                && ((List<object>)((Dictionary<string, object>)items[1])["values"]).Count == 0);
            first = (Dictionary<string, object>)MetaFieldsUserDef.Items(defs, null)[0];
            Expect("define no values", !first.ContainsKey("values"));
        }

        static Dictionary<string, object> Map(string key, object value)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map[key] = value;
            return map;
        }

        static void Bad(string name, Dictionary<string, object> body)
        {
            try
            {
                MetaAccounts.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name + " status", ex.Status == 400);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void Field(string name, Dictionary<string, object> body, string field)
        {
            try
            {
                MetaFieldsReq.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name + " field", ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
