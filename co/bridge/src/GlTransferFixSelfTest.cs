using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的结转补充部分：数据权限、自定义转账的前后依赖、期间损益已做过、部分保存的补救文案。
    // 不连库。由 GlTransferSelfTest.Run 调用。
    internal static class GlTransferFixSelfTest
    {
        public static void Run()
        {
            CheckPerm();
            CheckPermLines();
            CheckChain();
            CheckYear();
            CheckDone();
            CheckRemedy();
        }

        // 科目、部门、项目受控：科目只给 6001 / 4103，部门只给 D1，项目只给 P:I1。
        static void CheckPerm()
        {
            GlTransferCodes codes = Codes();
            PermContext p = Controlled();
            Expect("perm ok", GlTransferPerm.Problem(p, "6001", Aux("D1", ""), codes) == null);
            Expect("perm account", GlTransferPerm.Problem(p, "6602", null, codes) == "科目 6602");
            Expect("perm dept", GlTransferPerm.Problem(p, "6001", Aux("D2", ""), codes) == "部门 D2");
            Expect("perm item by account class", GlTransferPerm.Problem(p, "6001", Aux("", "I1"), codes) == null);
            Expect("perm item denied", GlTransferPerm.Problem(p, "6001", Aux("", "I2"), codes) != null);
            p.GlSubjCtl = false;
            Expect("perm subject option off", GlTransferPerm.Problem(p, "6602", null, codes) == null);
            PermContext boss = Controlled();
            boss.Supervisor = true;
            Expect("perm supervisor", GlTransferPerm.Problem(boss, "6602", Aux("D2", "I2"), codes) == null);
            Expect("perm no snapshot", Status(delegate { GlTransferPerm.Check(null, "6001", null, codes); }) == 500);
            Expect("perm accounts 403", Status(delegate { GlTransferPerm.Accounts(Controlled(), new string[] { "4103", "6602" }); }) == 403);
            List<string[]> pairs = new List<string[]>();
            pairs.Add(new string[] { "1", "转", "6001", "4103" });
            Expect("perm pairs ok", Status(delegate { GlTransferPerm.Pairs(Controlled(), pairs); }) == 0);
        }

        static void CheckPermLines()
        {
            GlTransferCodes codes = Codes();
            GlTransferPlan plan = new GlTransferPlan();
            GlTransferVoucher v = new GlTransferVoucher();
            v.Draft = new GlDraft();
            v.Draft.Lines.Add(GlTransferLines.Line("6001", "d", true, 10m, Aux("D1", "")));
            v.Draft.Lines.Add(GlTransferLines.Line("4103", "d", false, 10m, null));
            plan.Vouchers.Add(v);
            Expect("perm lines ok", Status(delegate { GlTransferPerm.Lines(Controlled(), plan, codes); }) == 0);
            v.Draft.Lines[0].Dept = "D9";
            Expect("perm lines 403", Status(delegate { GlTransferPerm.Lines(Controlled(), plan, codes); }) == 403);
            List<GlTransferBalRow> rows = new List<GlTransferBalRow>();
            GlTransferBalRow row = new GlTransferBalRow();
            row.Code = "6001";
            row.Aux = Aux("D2", "");
            rows.Add(row);
            Expect("perm source rows 403", Status(delegate { GlTransferPerm.Rows(Controlled(), rows, codes); }) == 403);
        }

        static void CheckChain()
        {
            GlCustomDef def = new GlCustomDef();
            def.TranId = "T002";
            def.Formulas.Add(GlTransferFormula.Parse("QM(6401,月)", "t："));
            List<string[]> made = new List<string[]>();
            GlTransferAsk ask = new GlTransferAsk();
            Expect("chain first", Status(delegate { GlTransferCustom.Chain(ask, def, made); }) == 0);
            made.Add(new string[] { "T001", "64019901" });
            Expect("chain overlap", Status(delegate { GlTransferCustom.Chain(ask, def, made); }) == 409);
            ask.Exclude = true;
            Expect("chain exclude", Status(delegate { GlTransferCustom.Chain(ask, def, made); }) == 0);
            ask.Exclude = false;
            ask.TranId = "T002";
            Expect("chain one tran", Status(delegate { GlTransferCustom.Chain(ask, def, made); }) == 0);
            ask.TranId = "";
            made[0][1] = "6602";
            Expect("chain disjoint", Status(delegate { GlTransferCustom.Chain(ask, def, made); }) == 0);
        }

        // 按年取数的定义：给 tran_id 时 400，不给时跳过（返回原因）；只按月取数的不拦。
        static void CheckYear()
        {
            GlCustomDef def = new GlCustomDef();
            def.TranId = "T100";
            def.Formulas.Add(GlTransferFormula.Parse("QM(4103,年,借)", "t："));
            def.Formulas.Add(GlTransferFormula.Parse("QM(4103,年,贷)*0.9", "t："));
            GlTransferAsk ask = new GlTransferAsk();
            ask.Period = 12;
            string why = GlTransferCustom.YearGate(ask, def);
            Expect("year skip", why != null && why.IndexOf("按年取数", StringComparison.Ordinal) >= 0);
            ask.TranId = "T100";
            Expect("year tran 400", Status(delegate { GlTransferCustom.YearGate(ask, def); }) == 400);
            GlCustomDef month = new GlCustomDef();
            month.TranId = "T001";
            month.Formulas.Add(GlTransferFormula.Parse("QM(6401,月)", "t："));
            month.Formulas.Add(GlTransferFormula.Parse("CE()", "t："));
            Expect("month ok", GlTransferCustom.YearGate(ask, month) == null);
        }

        // 本期已有期间损益凭证（同 12f4f11）：缺的那一类照常生成并列出已有的，同类或认不出类时 409，什么都不缺时 409。
        static void CheckDone()
        {
            GlTransferCodes codes = Codes();
            Expect("pack of", GlTransferPnlDone.PackOf(codes, "6001") == GlTransferPnl.Income
                && GlTransferPnlDone.PackOf(codes, "6602") == GlTransferPnl.Expense && GlTransferPnlDone.PackOf(codes, "4103") == null);
            List<string[]> existing = new List<string[]>();
            existing.Add(new string[] { "转-355", "转", "355", GlTransferPnl.Income });
            List<object> into = new List<object>();
            GlTransferPnlDone.Filter(Packs(GlTransferPnl.Expense), existing, into);
            Dictionary<string, object> one = (Dictionary<string, object>)into[0];
            Expect("done completes missing", into.Count == 1 && (int)one["no"] == 355 && (string)one["pack"] == GlTransferPnl.Income);
            Expect("done same pack", Status(delegate { GlTransferPnlDone.Filter(Packs(GlTransferPnl.Income), existing, new List<object>()); }) == 409);
            List<object> repeated = new List<object>();
            GlTransferPnlDone.Filter(Packs(GlTransferPnl.Income), existing, repeated, true);
            Expect("done repeat ok", repeated.Count == 1);
            Expect("done nothing missing", Status(delegate { GlTransferPnlDone.Filter(Packs(null), existing, new List<object>()); }) == 409);
            existing[0][3] = GlTransferPnlDone.Unknown;
            Expect("done unknown", Status(delegate { GlTransferPnlDone.Filter(Packs(GlTransferPnl.Expense), existing, new List<object>()); }) == 409);
            into = new List<object>();
            GlTransferPnlDone.Filter(Packs(GlTransferPnl.Income), new List<string[]>(), into);
            Expect("done none", into.Count == 0);
        }

        static List<string> Packs(string pack)
        {
            List<string> list = new List<string>();
            if (pack != null)
            {
                list.Add(pack);
            }
            return list;
        }

        static void CheckRemedy()
        {
            GlTransferPlan plan = Plan(2);
            plan.Ask = new GlTransferAsk { Year = 2026, Period = 1 };
            Expect("remedy none saved", GlTransferSave.Remedy(plan) == "");
            // 仅预分配了凭证号但未写入 OutNo，不计入已保存。
            plan.Vouchers[0].Key = new GlKey { Year = 2026, Period = 1, Sign = "转", No = 5 };
            Expect("remedy no outno", GlTransferSave.Remedy(plan) == "");
            plan.Vouchers[0].OutNo = "GL0000000000001";
            plan.Vouchers[1].Key = new GlKey { Year = 2026, Period = 1, Sign = "转", No = 6 };
            Expect("remedy custom", GlTransferSave.Remedy(plan).IndexOf("自定义转账", StringComparison.Ordinal) >= 0);
            plan.Ask.AllowRepeat = true;
            string repeatRemedy = GlTransferSave.Remedy(plan);
            Expect("remedy repeat", repeatRemedy.Contains("allow_repeat") && repeatRemedy.Contains("tran_id")
                && repeatRemedy.Contains("重复提交原请求会再次生成"));
            plan.Ask.AllowRepeat = false;
            BridgeException refused = GlTransferSave.FailAt(plan, 1, new BridgeException(409, "state_mismatch", GlSaveSvc.TimeShort));
            Expect("failat refused", refused.Status == 504 && refused.Message.Contains("转-5")
                && !refused.Message.Contains("转-6") && refused.Message.Contains("第 2 张未保存"));
            BridgeException unknown = GlTransferSave.FailAt(plan, 1, new BridgeException(504, "outcome_unknown", "结果不明"));
            Expect("failat unknown", unknown.Status == 504 && unknown.Message.Contains("转-5")
                && !unknown.Message.Contains("转-6") && unknown.Message.Contains("第 2 张结果未确认"));
            plan.Vouchers[1].OutNo = "GL0000000000002";
            Expect("remedy all saved", GlTransferSave.Remedy(plan) == "");
        }

        static GlTransferPlan Plan(int count)
        {
            GlTransferPlan plan = new GlTransferPlan();
            for (int i = 0; i < count; i++)
            {
                plan.Vouchers.Add(new GlTransferVoucher());
            }
            return plan;
        }

        static PermContext Controlled()
        {
            PermContext p = new PermContext();
            p.Acc = "999";
            p.Operator = "U1";
            p.Year = 2025;
            p.DateYear = 2025;
            p.AcctYear = 2025;
            p.GlSubjCtl = true;
            p.On.Add(PermObj.Account);
            p.On.Add(PermObj.Department);
            p.On.Add(PermObj.Item);
            p.Codes[PermObj.Account] = Set("6001", "4103");
            p.Codes[PermObj.Department] = Set("D1");
            p.Codes[PermObj.Item] = Set("P" + PermContext.PairSep + "I1");
            return p;
        }

        static HashSet<string> Set(params string[] codes)
        {
            return new HashSet<string>(codes, StringComparer.OrdinalIgnoreCase);
        }

        static GlTransferCodes Codes()
        {
            GlTransferCodes codes = new GlTransferCodes();
            codes.Add(Code("6001", "0", "损益", "P"));
            codes.Add(Code("6602", "1", "损益", ""));
            codes.Add(Code("4103", "0", "权益", ""));
            return codes;
        }

        static Dictionary<string, object> Code(string code, string property, string cls, string itemClass)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["ccode"] = code;
            row["bend"] = "1";
            row["bproperty"] = property;
            row["cclass"] = cls;
            row["cass_item"] = itemClass;
            return row;
        }

        static string[] Aux(string dept, string item)
        {
            return new string[] { dept, "", "", "", "", item };
        }

        // 运行一段代码：不抛异常为 0，BridgeException 为它的状态码。
        static int Status(Action action)
        {
            try
            {
                action();
                return 0;
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("gl transfer fix " + name);
            }
        }
    }
}
