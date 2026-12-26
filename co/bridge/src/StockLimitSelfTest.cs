using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的限额领料单部分：类型登记、字段名单、状态与闸门的纯判断。不连库、不建 COM。
    internal static class StockLimitSelfTest
    {
        public static void Run()
        {
            VoucherKind kind = Kinds.Find(StockLimit.KindName);
            CheckKind(kind);
            CheckFields(kind);
            CheckMade();
            CheckState();
            CheckUpdate();
            CheckRound();
            CheckPreLogin(kind);
            CheckClose();
            CheckSavedReload(kind);
        }

        // 保存后的数据权限核对按重读的授权：没有数据库时读不到，不能沿用本请求原来的快照。
        static void CheckSavedReload(VoucherKind kind)
        {
            using (WorkContext ctx = new WorkContext())
            {
                WorkItem item = new WorkItem();
                item.Path = "/u8co/v1/vouchers/update";
                item.Acc = "998";
                item.Year = "2024";
                item.Operator = "op1";
                ctx.Item = item;
                ctx.Perm = new PermContext();
                StockAt at = new StockAt();
                StockLimit.GuardSaved(ctx, kind, at, delegate { return 7; });
                bool failed = false;
                try
                {
                    at.After(null);
                }
                catch (Exception)
                {
                    failed = true;
                }
                Expect("saved reload", failed && ctx.Perm == null);
            }
        }

        static void CheckKind(VoucherKind kind)
        {
            Expect("kind", kind.StType == "39" && kind.HeadTable == "MatchVouch" && kind.VerifierColumn == "");
            Expect("plan ops", kind.Creatable && kind.Updatable && kind.Deletable);
            Expect("round ops", kind.Verifiable && kind.Closable && StockMisc.Handles(kind));
            Expect("listed", ListKinds.Find(kind.Name) != null);
            Expect("permissions", PermRegistry.ForKey("voucher:" + kind.Name) != null && PermRegistry.ForKey("write:limit_issue:close") != null);
            Expect("no verifier sql", CoRows.VerifierCols(kind).IndexOf("N'' as verifier", StringComparison.Ordinal) == 0
                && CoRows.VerifierCols(Kinds.Find("stock_check")).IndexOf("N''", StringComparison.Ordinal) < 0);
        }

        static void CheckFields(VoucherKind kind)
        {
            foreach (string name in new string[] { "plandate", "cpspcode", "quantity", "cmpid", "cfree1", "cdefine16" })
            {
                Expect("head " + name, StockDom.MetaAllowed(kind, true, name));
            }
            foreach (string name in new string[] { "cwhcode", "iplanquantity", "iplannum", "impoids", "cdefine22", "cfree10" })
            {
                Expect("line " + name, StockDom.MetaAllowed(kind, false, name));
            }
            foreach (string name in new string[] { "iactiquantity", "isignquantity", "isumactiquantity", "ccode", "cdivisioncode", "rdsid", "cposition" })
            {
                Expect("locked " + name, !StockDom.MetaAllowed(kind, false, name));
            }
            Expect("locked head", !StockDom.MetaAllowed(kind, true, "ccloser") && !StockDom.MetaAllowed(kind, true, "cvouchcode")
                && !StockDom.MetaAllowed(kind, true, "intmaxcode"));
            Expect("columns", StockDom.MiscQty(kind) == "iPlanQuantity" && StockDom.MiscNum(kind) == "iPlanNum" && StockDom.LineWh(kind));
            foreach (string ok in new string[] { "", "0", "0.00", "2.5" })
            {
                StockDom.MiscLineQty(kind, ok);
            }
            Refused("plan negative", 400, delegate { StockDom.MiscLineQty(kind, "-1"); });
            Refused("plan text", 400, delegate { StockDom.MiscLineQty(kind, "x"); });
            StockLimit.RequireNew("P1", "1");
            Refused("product", 400, delegate { StockLimit.RequireNew("", "1"); });
            Refused("quantity", 400, delegate { StockLimit.RequireNew("P1", "0"); });
        }

        static void CheckMade()
        {
            Expect("makes", string.Join(",", StockMisc.MadeTypes(StockLimit.St)) == "material_out");
            Expect("made filter", StockMisc.MadeFilter(StockLimit.St) == "(r.cSource like N'限额领料')");
            Dictionary<string, object> head = Map("cSource", "限额领料", "cBusType", "限额领料");
            Expect("made by", StockMisc.MadeBy(Kinds.Find("other_out"), head) == "" && StockMisc.MadeBy(Kinds.Find("material_out"), head) == "");
        }

        static void CheckState()
        {
            Dictionary<string, object> state = new Dictionary<string, object>();
            StockLimit.AddState(state, Map("cCloser", "", "round_lines", "0"));
            Expect("state idle", !(bool)state["closed"] && !(bool)state["round_open"]);
            StockLimit.AddState(state, Map("cCloser", "张三", "round_lines", "1"));
            Expect("state open", (bool)state["closed"] && (bool)state["round_open"]);
            StockLimit.RefuseClosed(Map("cCloser", ""));
            Refused("closed", 409, delegate { StockLimit.RefuseClosed(Map("cCloser", "张三")); });
        }

        // 分过单之后只能改计划数量。
        static void CheckUpdate()
        {
            Dictionary<string, object> plan = Map("op", "update", "line_id", 1, "iPlanQuantity", 3);
            Dictionary<string, object> fresh = Map("splits", "0");
            Dictionary<string, object> split = Map("splits", "1");
            Dictionary<string, object> none = new Dictionary<string, object>();
            StockLimit.RefuseUpdate(fresh, Map("cmemory", "x"), new object[] { Map("op", "delete", "line_id", 1) });
            StockLimit.RefuseUpdate(split, none, new object[] { plan });
            Refused("head after split", 409, delegate { StockLimit.RefuseUpdate(split, Map("cmemory", "x"), new object[] { plan }); });
            Refused("delete after split", 409, delegate
            {
                StockLimit.RefuseUpdate(split, none, new object[] { plan, Map("op", "delete", "line_id", 2) });
            });
            Refused("add after split", 409, delegate
            {
                StockLimit.RefuseUpdate(split, none, new object[] { Map("op", "add", "iplanquantity", 1) });
            });
            Refused("warehouse after split", 409, delegate
            {
                StockLimit.RefuseUpdate(split, none, new object[] { Map("op", "update", "line_id", 1, "cwhcode", "W01") });
            });
        }

        static void CheckRound()
        {
            List<Dictionary<string, object>> outs = new List<Dictionary<string, object>>();
            Converter<Dictionary<string, object>, string> code = delegate(Dictionary<string, object> row) { return (string)row["cCode"]; };
            StockLimit.RequireRoundDone(outs, code);
            StockLimit.RefuseVerified(outs);
            outs.Add(Map("ID", 7, "cCode", "0000000007", "cHandler", "张三"));
            StockLimit.RequireRoundDone(outs, code);
            Refused("delete verified", 409, delegate { StockLimit.RefuseVerified(outs); });
            outs.Add(Map("ID", 8, "cCode", "0000000008", "cHandler", ""));
            Refused("round unverified", 409, delegate { StockLimit.RequireRoundDone(outs, code); });
            try
            {
                StockLimit.RequireRoundDone(outs, delegate { return ""; });
            }
            catch (BridgeException ex)
            {
                Expect("hidden code", ex.Message == "本轮有材料出库单未审核，不能结束本轮");
            }
            List<Dictionary<string, object>> docs = StockLimit.Docs(outs, code);
            Expect("docs", docs.Count == 2 && (string)docs[1]["type"] == "material_out" && (int)docs[1]["id"] == 8
                && (string)docs[1]["code"] == "0000000008");
        }

        // 范围锁让本单在事务里不能再多出材料出库单；按单号查，本单删除之后仍查得到。
        static void CheckOutsSql()
        {
            foreach (bool round in new bool[] { false, true })
            {
                string sql = StockLimit.OutsSql(round);
                Expect("outs lock", sql.Contains("UPDLOCK, HOLDLOCK") && sql.Contains("r.cBusCode=?") && !sql.Contains("from MatchVouch "));
            }
        }

        static void CheckPreLogin(VoucherKind kind)
        {
            CheckOutsSql();
            WorkItem item = new WorkItem();
            item.Type = kind;
            item.Action = "verify";
            StockLimit.CheckAction(item);
            item.Action = "unverify";
            Refused("unverify", 400, delegate { StockLimit.CheckAction(item); });
            item.Head = Map("planDate", "2026/01/02");
            Refused("date", 400, delegate { StockLimit.CheckRequest(item, "/u8co/v1/vouchers/create"); });
        }

        static void CheckClose()
        {
            VoucherCloseSpec spec = VoucherCloseSpec.Find(StockLimit.KindName);
            Expect("close spec", spec.StType == "39" && !spec.RowClose && !spec.RequireVerified && spec.NoWorkflow && spec.BodyCloserCol == "");
            Dictionary<int, string> none = new Dictionary<int, string>();
            VoucherClose.Gate(spec, "close", Map("verifier", "", "closer", ""), none, null);
            VoucherClose.Gate(spec, "open", Map("verifier", "", "closer", "张三"), none, null);
            Refused("open twice", 409, delegate { VoucherClose.Gate(spec, "open", Map("verifier", "", "closer", ""), none, null); });
            Refused("close line", 400, delegate { VoucherClose.Gate(spec, "close", Map("closer", ""), none, new int[] { 1 }); });
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Refused(string name, int status, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == status);
                return;
            }
            Expect(name, false);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("StockLimitSelfTest " + name);
            }
        }
    }
}
