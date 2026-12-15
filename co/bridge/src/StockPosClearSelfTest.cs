using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的取消货位部分（vouchers/position_clear）：类型登记、line_id 解析、写路由登记与分类、权限规则、
    // 预演模式、行挑选、前提判断、SQL 形状、响应。不连库、不建 COM。
    internal static class StockPosClearSelfTest
    {
        public static void Run()
        {
            CheckKinds();
            CheckLine();
            CheckRoute();
            CheckRules();
            CheckPermit();
            CheckPolicy();
            CheckPick();
            CheckSql();
            CheckBody();
        }

        static void CheckKinds()
        {
            for (int i = 0; i < StockPosClear.KindNames.Length; i++)
            {
                VoucherKind kind = Kinds.Find(StockPosClear.KindNames[i]);
                True("posclear kind " + StockPosClear.KindNames[i], kind != null && StockPosClear.Handles(kind)
                    && !string.IsNullOrEmpty(kind.StType) && kind.SubId == "ST");
            }
            string[] others = new string[] { "transfer", "position_adjust", "stock_opening", "sale_order", "dispatch" };
            for (int i = 0; i < others.Length; i++)
            {
                VoucherKind kind = Kinds.Find(others[i]);
                Refused("posclear refuses " + others[i], 400, "bad_request", delegate { StockPosClear.GuardKind(kind); });
            }
        }

        static void CheckLine()
        {
            True("posclear line absent", StockPosClear.LineOf(Body(null)) == 0);
            True("posclear line given", StockPosClear.LineOf(Body(12)) == 12);
            Refused("posclear line zero", 400, "bad_request", delegate { StockPosClear.LineOf(Body(0)); });
            Refused("posclear line text", 400, "bad_request", delegate { StockPosClear.LineOf(Body("12")); });
        }

        // 写闸门、写入分类（单列 op）、预演模式。
        static void CheckRoute()
        {
            True("posclear write", WriteGate.IsWrite(StockPosClear.Path));
            WriteRequestInfo info = WriteClass.Of(StockPosClear.Path, Body(null));
            True("posclear class", info != null && info.Type == "other_out" && info.Op == StockPosClear.Op
                && WriteClass.IsOp(info.Op));
            True("posclear dry", DryRunModes.Lookup("vouchers/position_clear", "other_out", StockPosClear.Op, "")
                == DryRunModes.Rollback);
            True("posclear dry other", DryRunModes.Lookup("vouchers/position_clear", "transfer", StockPosClear.Op, "")
                == DryRunModes.Refuse);
        }

        // 每种类型各有一条规则；update、delete 的权限不连带放行（键各自独立）。
        static void CheckRules()
        {
            for (int i = 0; i < StockPosClear.KindNames.Length; i++)
            {
                string name = StockPosClear.KindNames[i];
                PermRule rule = PermRegistry.ForKey(StockPosClear.RuleKey(name));
                True("posclear rule " + name, rule != null && rule.Auths.Length == 1 && rule.Auths[0] == "ST010813"
                    && rule.Objs.Length == 2 && rule.Objs[0].Obj == PermObj.Warehouse
                    && rule.Objs[1].Obj == PermObj.Inventory);
            }
            True("posclear no extra rule", PermRegistry.ForKey(StockPosClear.RuleKey("transfer")) == null);
        }

        // 数据权限：没有表体行的单据也要过仓库权限；有行时仓库、存货逐行判断。
        static void CheckPermit()
        {
            PermContext perm = new PermContext();
            perm.Acc = "999";
            perm.Operator = "U1";
            perm.On.Add(PermObj.Warehouse);
            perm.SetOption(PermModuleOptions.ST, PermObj.Warehouse, true);
            HashSet<string> wh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            wh.Add("01");
            perm.Codes[PermObj.Warehouse] = wh;
            PermRule rule = PermRegistry.ForKey(StockPosClear.RuleKey("other_out"));
            PosClearDoc empty = Doc(0);
            empty.Warehouse = "02";
            Refused("posclear permit empty denied", 403, "no_permission",
                delegate { StockPosClear.Permit(perm, rule, empty); });
            empty.Warehouse = "01";
            StockPosClear.Permit(perm, rule, empty);
            PosClearDoc rows = Doc(0);
            rows.Warehouse = "02";
            rows.Inventory.Add("I900001");
            Refused("posclear permit rows denied", 403, "no_permission",
                delegate { StockPosClear.Permit(perm, rule, rows); });
        }

        // 写入策略按 op 隔离：放行 update、delete 不放行取消货位，放行取消货位不放行 update、delete。
        static void CheckPolicy()
        {
            DateTime now = new DateTime(2026, 10, 5, 10, 0, 0, DateTimeKind.Local);
            WritePolicySnapshot edit = Policy("['update','delete']");
            Allowed("posclear policy edit ok", edit, "update", now, true);
            Allowed("posclear policy delete ok", edit, "delete", now, true);
            Allowed("posclear policy edit isolates", edit, StockPosClear.Op, now, false);
            WritePolicySnapshot clear = Policy("['" + StockPosClear.Op + "']");
            Allowed("posclear policy clear ok", clear, StockPosClear.Op, now, true);
            Allowed("posclear policy clear no update", clear, "update", now, false);
            Allowed("posclear policy clear no delete", clear, "delete", now, false);
        }

        static WritePolicySnapshot Policy(string ops)
        {
            string json = "{'version':1,'accounts':{'801':{'allow':[{'type':'other_out','ops':" + ops + "}]}}}";
            return WritePolicySnapshot.Parse(json.Replace('\'', '"'), DateTime.UtcNow);
        }

        static void Allowed(string name, WritePolicySnapshot snap, string op, DateTime now, bool want)
        {
            WriteRequestInfo info = new WriteRequestInfo();
            info.Acc = "801";
            info.Type = "other_out";
            info.Op = op;
            info.Operator = "op001";
            info.Path = "/u8co/v1/vouchers/" + op;
            BridgeException ex = WritePolicyEval.Check(snap, info, now);
            True(name, want ? ex == null : ex != null && ex.Code == "write_not_allowed");
        }

        static void CheckPick()
        {
            List<Dictionary<string, object>> lines = new List<Dictionary<string, object>>();
            lines.Add(Line("11", "I900001"));
            lines.Add(Line("12", "I900002"));
            PosClearDoc whole = Doc(0);
            StockPosClearSql.Pick(whole, lines);
            True("posclear pick whole", whole.Inventory.Count == 2);
            PosClearDoc one = Doc(12);
            StockPosClearSql.Pick(one, lines);
            True("posclear pick line", one.Inventory.Count == 1 && one.Inventory[0] == "I900002");
            Refused("posclear pick unknown", 400, "bad_request",
                delegate { StockPosClearSql.Pick(Doc(99), lines); });
            PosClearDoc ok = Doc(0);
            ok.BinWarehouse = true;
            ok.Rows = 2;
            StockPosClearSql.RequireBins(ok);
            ok.Rows = 0;
            Refused("posclear no rows", 409, "state_mismatch", delegate { StockPosClearSql.RequireBins(ok); });
            ok.Rows = 2;
            ok.BinWarehouse = false;
            Refused("posclear no bin wh", 409, "state_mismatch", delegate { StockPosClearSql.RequireBins(ok); });
        }

        static void CheckSql()
        {
            VoucherKind kind = Kinds.Find("other_out");
            True("posclear head sql", StockPosClearSql.HeadSql(kind).Contains("from RdRecord09 h with (updlock, rowlock)")
                && StockPosClearSql.HeadSql(kind).EndsWith("where h.ID=?", StringComparison.Ordinal));
            True("posclear lines sql", StockPosClearSql.LinesSql(kind).EndsWith("from rdrecords09 b where b.ID=?",
                StringComparison.Ordinal));
            True("posclear filled sql", StockPosClearSql.FilledSql(kind, true).EndsWith("and b.AutoID=?",
                StringComparison.Ordinal) && !StockPosClearSql.FilledSql(kind, false).Contains("b.AutoID"));
        }

        static void CheckBody()
        {
            VoucherKind kind = Kinds.Find("other_out");
            PosClearDoc doc = Doc(0);
            doc.Id = 7;
            doc.Rows = 3;
            Dictionary<string, object> whole = StockPosClear.Body(kind, doc);
            True("posclear body", (int)whole["id"] == 7 && (int)whole["cleared"] == 3
                && !whole.ContainsKey(StockPosClear.LineKey));
            doc.Line = 12;
            True("posclear body line", (int)StockPosClear.Body(kind, doc)[StockPosClear.LineKey] == 12);
        }

        static Dictionary<string, object> Body(object line)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["type"] = "other_out";
            if (line != null)
            {
                body[StockPosClear.LineKey] = line;
            }
            return body;
        }

        static Dictionary<string, object> Line(string id, string inventory)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["line"] = id;
            row["cinvcode"] = inventory;
            return row;
        }

        static PosClearDoc Doc(int line)
        {
            PosClearDoc doc = new PosClearDoc();
            doc.Line = line;
            return doc;
        }

        static void Refused(string name, int status, string code, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                True(name, ex.Status == status && ex.Code == code);
                return;
            }
            throw new InvalidOperationException(name + ": no error");
        }

        static void True(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
