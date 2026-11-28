using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的人员设置 / 取消业务员（archives/person_salesperson）：请求解析、写后回读判定、响应体、
    // 权限与写入分类、预演模式、锁键、不进客户路由表。不连库。
    internal static class ArcSalespersonSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckLanded();
            CheckBody();
            CheckRoute();
            CheckLocks();
        }

        static void CheckParse()
        {
            ArcSalespersonAsk ask = ArcSalesperson.Parse(Body("P900011", true));
            Expect("parse on", ask.Code == "P900011" && ask.Salesperson && ask.Dept == null && ask.ValidDate == null
                && !ask.Expect.HasValue);
            Dictionary<string, object> full = Body("P900011", true);
            full["dept"] = "D901";
            full["valid_date"] = "2026-10-20";
            full["expect"] = false;
            ask = ArcSalesperson.Parse(full);
            Expect("parse full", ask.Dept == "D901" && ask.ValidDate == "2026-10-20" && ask.Expect.HasValue && !ask.Expect.Value);
            ask = ArcSalesperson.Parse(Body("P900011", false));
            Expect("parse off", !ask.Salesperson);
            Dictionary<string, object> nil = Body("P900011", true);
            nil["expect"] = null;
            Expect("parse expect null", !ArcSalesperson.Parse(nil).Expect.HasValue);
            CheckRejects();
        }

        static void CheckRejects()
        {
            Rejected("code missing", Body(null, true));
            Rejected("code long", Body(new string('P', 31), true));
            Rejected("code padded", Body(" P900011", true));
            Rejected("flag missing", Body("P900011", null));
            Dictionary<string, object> text = Body("P900011", true);
            text["salesperson"] = "1";
            Rejected("flag text", text);
            Dictionary<string, object> bad = Body("P900011", true);
            bad["expect"] = "true";
            Rejected("expect text", bad);
            bad = Body("P900011", true);
            bad["dept"] = new string('D', 13);
            Rejected("dept long", bad);
            bad["dept"] = "";
            Rejected("dept empty", bad);
            bad = Body("P900011", true);
            bad["valid_date"] = "2026/10/20";
            Rejected("date slash", bad);
            bad["valid_date"] = "1899-12-31";
            Rejected("date old", bad);
            bad["valid_date"] = "2026-02-30";
            Rejected("date calendar", bad);
            bad = Body("P900011", false);
            bad["dept"] = "D901";
            Rejected("dept when off", bad);
            bad = Body("P900011", false);
            bad["valid_date"] = "2026-10-20";
            Rejected("date when off", bad);
        }

        // 回读：标志位与 Person 行都要等于请求；设为业务员时部门也要对上（不分大小写）。
        static void CheckLanded()
        {
            ArcSalespersonAsk on = ArcSalesperson.Parse(Body("P900011", true));
            ArcSalespersonAsk off = ArcSalesperson.Parse(Body("P900011", false));
            Expect("landed on", ArcSalespersonSql.Landed(on, "D901", Hr("1"), Person("d901")));
            Expect("landed on dept", !ArcSalespersonSql.Landed(on, "D901", Hr("1"), Person("D902")));
            Expect("landed on no person", !ArcSalespersonSql.Landed(on, "D901", Hr("1"), null));
            Expect("landed on flag", !ArcSalespersonSql.Landed(on, "D901", Hr("0"), Person("D901")));
            Expect("landed on no hr", !ArcSalespersonSql.Landed(on, "D901", null, Person("D901")));
            Expect("landed off", ArcSalespersonSql.Landed(off, null, Hr("0"), null));
            Expect("landed off person left", !ArcSalespersonSql.Landed(off, null, Hr("0"), Person("D901")));
            Expect("landed off flag", !ArcSalespersonSql.Landed(off, null, Hr("1"), null));
            Expect("sql params", Count(ArcSalespersonSql.CurrentSql, '?') == 1 && Count(ArcSalespersonSql.PersonSql, '?') == 1
                && Count(ArcSalespersonSql.DeptSql, '?') == 1);
            Expect("sql end level", ArcSalespersonSql.DeptSql.IndexOf("bDepEnd=1", StringComparison.Ordinal) > 0);
        }

        static void CheckBody()
        {
            ArcSalespersonAsk ask = ArcSalesperson.Parse(Body("P900011", true));
            Dictionary<string, object> body = ArcSalesperson.Body(ask, true, false);
            Expect("body", (bool)body["ok"] && (string)body["archive"] == "person" && (string)body["code"] == "P900011"
                && (bool)body["salesperson"] && (bool)body["changed"] && !body.ContainsKey("dry_run") && body.Count == 5);
            Dictionary<string, object> dry = ArcSalesperson.Body(ask, false, true);
            Expect("dry body", (bool)dry["dry_run"] && (string)dry["mode"] == DryRunModes.Validate && !(bool)dry["changed"]);
        }

        static void CheckRoute()
        {
            PermRule rule = PermRegistry.ForKey(ArcSalesperson.RuleKey);
            Expect("rule", rule != null && rule.Auths.Length == 1 && rule.Auths[0] == "AS020T");
            Expect("rule key", ArcSalesperson.RuleKey == ArcGuard.RuleKey("person", ArcSalesperson.Op));
            Expect("write gate", WriteGate.IsWrite(ArcSalesperson.Path));
            WriteRequestInfo info = WriteClass.Of(ArcSalesperson.Path, Body("P900011", true));
            Expect("write class", info != null && info.Type == "archives" && info.Op == "person_salesperson");
            Expect("op name", WriteClass.IsOp("person_salesperson") && WriteClass.IsOp("update"));
            Expect("not update", WriteClass.RuleOps(ArcSalesperson.Path).Count == 1
                && WriteClass.RuleOps(ArcSalesperson.Path)[0] == "person_salesperson");
            Expect("dry mode", DryRunModes.Lookup("archives/person_salesperson", "", "", "") == DryRunModes.Validate);
            Expect("not customer op", !ArcCustomerOps.Is(ArcSalesperson.Op) && !ArcCustomerOps.IsPath(ArcSalesperson.Path));
            Expect("routed", Array.IndexOf(ArcCustomerOps.AllOps(), ArcSalesperson.Op) >= 0);
            ArcRoutes.Check(ArcSalesperson.Op, Body("P900011", true));
        }

        static void CheckLocks()
        {
            WorkItem item = new WorkItem();
            item.Config = new BridgeConfig();
            item.Config.SerializeWrites = false;
            item.Path = ArcSalesperson.Path;
            item.Body = Body("p900011", true);
            string[] keys = DocLocks.KeysOf(item);
            Expect("lock person", Array.IndexOf(keys, "arc:person:P900011") >= 0);
            Expect("lock write", Array.IndexOf(keys, "arc:write") >= 0);
        }

        static Dictionary<string, object> Hr(string flag)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["flag"] = flag;
            row["dept"] = "D901";
            return row;
        }

        static Dictionary<string, object> Person(string dept)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["dept"] = dept;
            return row;
        }

        static Dictionary<string, object> Body(string code, bool? flag)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            if (code != null)
            {
                body["code"] = code;
            }
            if (flag.HasValue)
            {
                body["salesperson"] = flag.Value;
            }
            return body;
        }

        static int Count(string text, char c)
        {
            int n = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == c)
                {
                    n++;
                }
            }
            return n;
        }

        static void Rejected(string name, Dictionary<string, object> body)
        {
            try
            {
                ArcSalesperson.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == "bad_request");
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
