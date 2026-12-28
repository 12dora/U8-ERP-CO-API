using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的期间损益结转（GlPnl）部分：只测纯逻辑（保存任务、回读核对的 coutsign、分录核对、预演与成功响应的形状同 12f4f11、
    // 生成后的去空与补生成、部分保存的消息、手工编号顺延、U8 提示、核对模式只能预演、字段名单与预演模式），
    // 不连库、不加载 U8 组件、不发 HTTP。由 GlTransferSelfTest 调用。
    internal static class GlPnlSelfTest
    {
        public static void Run()
        {
            CheckJob();
            CheckLines();
            CheckDetail();
            CheckBody();
            CheckGates();
            CheckSettle();
            CheckPermFirst();
            CheckLater();
            CheckNotice();
            CheckRegistry();
            GlFxDtoSelfTest.Run();
        }

        static GlPnlPlan Plan(bool exclude)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["fiscal_year"] = 2026;
            body["period"] = 9;
            if (exclude)
            {
                body["exclude_existing"] = true;
            }
            GlPnlPlan plan = new GlPnlPlan();
            plan.Base = new GlTransferPlan();
            plan.Base.Ask = GlTransferReq.Parse(GlTransferReq.PnlPath, body, true, 2026);
            plan.Base.Date = "2026-09-30";
            plan.Base.Maker = "张三";
            plan.Pairs.Add(new string[] { "1", "转", "801", "803" });
            GlPnlVoucher v = new GlPnlVoucher();
            v.Pack = GlTransferPnl.Income;
            v.Sign = "转";
            v.Profit = "803";
            v.OutNo = "GL0000000000009";
            v.Lines.Add(Line("801", 120m, 0m, "D1"));
            v.Lines.Add(Line("803", 0m, 120m, ""));
            plan.Vouchers.Add(v);
            return plan;
        }

        // 支出凭证：本年利润在第一行（借方），同 U8 生成的顺序。
        static GlPnlVoucher Expense(string outNo)
        {
            GlPnlVoucher v = new GlPnlVoucher();
            v.Pack = GlTransferPnl.Expense;
            v.Sign = "转";
            v.Profit = "803";
            v.OutNo = outNo;
            v.Lines.Add(Line("803", 50m, 0m, ""));
            v.Lines.Add(Line("802", 0m, 50m, ""));
            return v;
        }

        static GlFxLine Line(string account, decimal debit, decimal credit, string dept)
        {
            GlFxLine line = new GlFxLine();
            line.Account = account;
            line.Debit = debit;
            line.Credit = credit;
            for (int i = 0; i < line.Aux.Length; i++)
            {
                line.Aux[i] = "";
            }
            line.Aux[0] = dept;
            return line;
        }

        static void CheckJob()
        {
            GlPnlPlan p = Plan(false);
            p.Vouchers[0].Lines[1].Aux[0] = "D1";
            GlFxJob job = GlPnl.Job(p, p.Vouchers[0]);
            Expect("job", All(job.OutSign == GlTransferReq.PnlSign, job.Name == "期间损益结转（收入）", job.Year == 2026, job.Period == 9,
                job.OutNo == "GL0000000000009", job.Lines != null, job.Lines.Count == 2));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Saved("801", "120", "0", GlTransferReq.PnlSign, "D1"));
            rows.Add(Saved("803", "0", "120", GlTransferReq.PnlSign, "D1"));
            Expect("saved ok", GlFxSave.Problem(rows, job) == null);
            CheckJobMoney(job, rows);
            rows[1]["cdept_id"] = "";
            string auxBad = GlFxSave.Problem(rows, job);
            Expect("saved aux mismatch", (auxBad ?? "").IndexOf("cdept_id", StringComparison.Ordinal) >= 0);
            rows[1] = Saved("803", "0", "120", GlFxReq.OutSign, "D1");
            string bad = GlFxSave.Problem(rows, job);
            Expect("out sign", (bad ?? "").IndexOf(GlTransferReq.PnlSign, StringComparison.Ordinal) >= 0);
            rows.RemoveAt(1);
            Expect("saved count mismatch", (GlFxSave.Problem(rows, job) ?? "").IndexOf("行数", StringComparison.Ordinal) >= 0);
        }

        // 回读金额按 SQL money（4 位小数）四舍五入后再比：5 位小数尾差容忍，第 4 位不同才报错。
        static void CheckJobMoney(GlFxJob job, List<Dictionary<string, object>> rows)
        {
            decimal origDebit = job.Lines[0].Debit;
            decimal origCredit = job.Lines[1].Credit;
            job.Lines[0].Debit = 120.12344m;
            job.Lines[1].Credit = 120.12345m;
            rows[0]["md"] = "120.1234";
            rows[1]["mc"] = "120.1235";
            Expect("saved 4dp round", GlFxSave.Problem(rows, job) == null);
            rows[1]["mc"] = "120.1234";
            Expect("saved 4dp diff", (GlFxSave.Problem(rows, job) ?? "").IndexOf("金额", StringComparison.Ordinal) >= 0);
            job.Lines[0].Debit = origDebit;
            job.Lines[1].Credit = origCredit;
            rows[0]["md"] = "120";
            rows[1]["mc"] = "120";
        }

        static void CheckLines()
        {
            PermContext open = new PermContext();
            List<GlFxLine> lines = Plan(false).Vouchers[0].Lines;
            GlFx.CheckLines(open, lines, "期间损益", null, true);
            lines[1].Credit = 100m;
            Expect("unbalanced", Status(delegate { GlFx.CheckLines(open, lines, "期间损益", null, true); }) == 409);
            Expect("empty", Status(delegate { GlFx.CheckLines(open, new List<GlFxLine>(), "期间损益", null, true); }) == 409);
            Expect("no snapshot", Status(delegate { GlFx.CheckLines(null, lines, "期间损益", null, true); }) == 500);
            // 费用科目一正一负互相抵消：合计为零但有非零行，照常通过；全是零行才 409。
            List<GlFxLine> offset = new List<GlFxLine>();
            offset.Add(Line("6602", 0m, 100m, ""));
            offset.Add(Line("6603", 0m, -100m, ""));
            GlFx.CheckLines(open, offset, "期间损益", null, true);
            offset[0].Credit = 0m;
            offset[1].Credit = 0m;
            Expect("all zero", Status(delegate { GlFx.CheckLines(open, offset, "期间损益", null, true); }) == 409);
            // 汇兑损益（offset 为假，同以前）：一正一负合计为零也 409。
            offset[0].Credit = 100m;
            offset[1].Credit = -100m;
            Expect("fx zero sum", Status(delegate { GlFx.CheckLines(open, offset, "汇兑损益", null, false); }) == 409);
            CheckItemClass();
            CheckAuxReq();
        }

        // 本年利润带辅助核算：U8 带出了必填辅助项时放行；缺少必填辅助项时保存前 409（中性文案并列出缺该维度的损益科目）。
        static void CheckAuxReq()
        {
            GlTransferCodes codes = new GlTransferCodes();
            codes.Add(CodeAux("801", false, false));
            codes.Add(CodeAux("802", true, false));
            codes.Add(CodeAux("803", true, false));
            codes.Add(CodeAux("804", false, true));
            List<GlFxLine> lines = new List<GlFxLine>();
            lines.Add(Line("803", 50m, 0m, "D1"));
            lines.Add(Line("801", 0m, 30m, ""));
            lines.Add(Line("802", 0m, 20m, "D1"));
            GlPnlCheck.CheckAux(codes, lines);
            lines[0].Aux[0] = "";
            Expect("aux missing 409", Status(delegate { GlPnlCheck.CheckAux(codes, lines); }) == 409);
            string msg = Message(delegate { GlPnlCheck.CheckAux(codes, lines); });
            Expect("aux missing text", All(
                msg == "U8 生成的分录缺少必填辅助核算（科目 803：部门；缺少该维度的损益科目：801），请在 U8 客户端结转",
                msg.IndexOf("802", StringComparison.Ordinal) < 0));
            List<GlFxLine> pLines = new List<GlFxLine>();
            pLines.Add(Line("804", 50m, 0m, ""));
            pLines.Add(Line("802", 0m, 50m, "D1"));
            string pMsg = Message(delegate { GlPnlCheck.CheckAux(codes, pLines); });
            Expect("person missing both", All(pMsg.IndexOf("科目 804：部门/人员", StringComparison.Ordinal) >= 0,
                pMsg.IndexOf("802", StringComparison.Ordinal) >= 0));
            pLines[0].Aux[0] = "D1";
            string pOnly = Message(delegate { GlPnlCheck.CheckAux(codes, pLines); });
            Expect("person missing person", All(pOnly.IndexOf("科目 804：人员", StringComparison.Ordinal) >= 0,
                pOnly.IndexOf("部门/", StringComparison.Ordinal) < 0));
        }

        static Dictionary<string, object> CodeAux(string code, bool dept, bool person)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["ccode"] = code;
            row["bdept"] = dept ? "1" : "0";
            row["bperson"] = person ? "1" : "0";
            return row;
        }

        // 项目数据权限：分录没带 citem_class 时按科目的项目大类（code.cass_item）回退；不给 codes 时找不到大类，403。
        static void CheckItemClass()
        {
            PermContext p = new PermContext();
            p.On.Add(PermObj.Item);
            p.Codes[PermObj.Item] = new HashSet<string>(new string[] { "00" + PermContext.PairSep + "P1" }, StringComparer.OrdinalIgnoreCase);
            GlTransferCodes codes = new GlTransferCodes();
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["ccode"] = "6602";
            row["cass_item"] = "00";
            codes.Add(row);
            List<GlFxLine> lines = new List<GlFxLine>();
            lines.Add(Line("6602", 50m, 0m, ""));
            lines.Add(Line("6602", 0m, 50m, ""));
            lines[0].Aux[5] = "P1";
            GlFx.CheckLines(p, lines, "期间损益", codes, true);
            Expect("item no codes", Status(delegate { GlFx.CheckLines(p, lines, "期间损益", null, true); }) == 403);
        }

        static void CheckDetail()
        {
            GlPnlPlan plan = Plan(true);
            plan.Vouchers.Add(Expense("GL0000000000010"));
            plan.Base.Excluded.Add(new Dictionary<string, object>());
            plan.Base.Skip("7", "6699", "损益科目不存在或不是末级科目");
            Dictionary<string, object> detail = GlPnl.Detail(plan);
            Expect("detail head", All((string)detail["kind"] == "pnl", !detail.ContainsKey("sign"), !detail.ContainsKey("no"),
                (string)detail["voucher_date"] == "2026-09-30", ((List<object>)detail["excluded"]).Count == 1,
                ((List<object>)detail["skipped"]).Count == 1, !detail.ContainsKey("existing")));
            List<object> vouchers = (List<object>)detail["vouchers"];
            Dictionary<string, object> one = (Dictionary<string, object>)vouchers[0];
            Dictionary<string, object> two = (Dictionary<string, object>)vouchers[1];
            Expect("detail voucher", All(vouchers.Count == 2, (decimal)one["debit"] == 120m, (decimal)one["credit"] == 120m,
                (int)one["lines_total"] == 2, (string)one["digest"] == GlTransferReq.PnlDigest, (string)one["pack"] == "income",
                (string)two["pack"] == "expense", (string)one["maker"] == "张三"));
            Dictionary<string, object> first = (Dictionary<string, object>)((List<object>)one["lines"])[0];
            Dictionary<string, object> second = (Dictionary<string, object>)((List<object>)one["lines"])[1];
            Expect("detail lines", All((string)first["account"] == "801", (string)first["dept"] == "D1", !second.ContainsKey("dept"),
                !second.ContainsKey("currency")));
            plan = Plan(false);
            plan.Base.Existing.Add(new Dictionary<string, object>());
            detail = GlPnl.Detail(plan);
            Expect("detail existing", All(!detail.ContainsKey("excluded"), ((List<object>)detail["existing"]).Count == 1));
        }

        static void CheckBody()
        {
            GlPnlPlan plan = Plan(false);
            plan.Vouchers[0].Rows = new List<Dictionary<string, object>>();
            plan.Vouchers[0].Rows.Add(Saved("801", "120", "0", GlTransferReq.PnlSign));
            plan.Vouchers[0].Rows.Add(Saved("803", "0", "120", GlTransferReq.PnlSign));
            Dictionary<string, object> body = GlPnl.Body(plan, "");
            Dictionary<string, object> one = (Dictionary<string, object>)((List<object>)body["vouchers"])[0];
            Expect("body head", All((bool)body["ok"], (int)body["count"] == 1, (string)body["out_sign"] == GlTransferReq.PnlSign,
                !body.ContainsKey("message"), !body.ContainsKey("existing")));
            Expect("body voucher", All((string)one["sign"] == "转", (int)one["no"] == 198, (int)one["period"] == 9, (int)one["lines"] == 2,
                (string)one["out_no"] == "GL0000000000009", (decimal)one["debit"] == 120m, (decimal)one["credit"] == 120m,
                (string)one["digest"] == GlTransferReq.PnlDigest, (string)one["pack"] == "income"));
            Expect("body message", (string)GlPnl.Body(plan, "9月之前有未记账凭证")["message"] == "9月之前有未记账凭证");
            // 部分保存：列出已保存的凭证和补救办法；一张都没保存时不给补救。
            plan.Vouchers.Add(Expense("GL0000000000010"));
            string text = GlPnl.Saved(plan, "第 2 张未保存（x）", false);
            Expect("partial", All(text.StartsWith("结转凭证已保存（转-198）", StringComparison.Ordinal),
                text.IndexOf("gl/transfer/pnl", StringComparison.Ordinal) > 0));
            plan.Vouchers[0].Rows = null;
            Expect("none saved", GlPnl.Saved(plan, "x", false).IndexOf("补救", StringComparison.Ordinal) < 0);
        }

        static void CheckGates()
        {
            // 手工编号：同一类别的第二张顺延；自动编号为 0。
            GlPnlPlan plan = Plan(false);
            plan.Manual = true;
            plan.NextNo["转"] = 31;
            GlPnlVoucher second = Expense("GL0000000000010");
            GlPnlCheck.Assign(plan, plan.Vouchers[0]);
            GlPnlCheck.Assign(plan, second);
            Expect("numbers", All(plan.Vouchers[0].No == 31, second.No == 32));
            plan.Manual = false;
            GlPnlCheck.Assign(plan, second);
            Expect("auto number", second.No == 0);
            // 缺省凭证日期：月末；登录日期在该期间内且早于月末时取登录日期；请求给了就用。
            GlTransferAsk ask = Plan(false).Ask;
            Expect("date login", GlPnlCheck.VoucherDate(ask, "2026-09-15") == "2026-09-15");
            Expect("date month end", GlPnlCheck.VoucherDate(ask, "2026-10-08") == "2026-09-30");
            Expect("date earlier login", GlPnlCheck.VoucherDate(ask, "2026-08-31") == "2026-09-30");
            Expect("date end login", GlPnlCheck.VoucherDate(ask, "2026-09-30") == "2026-09-30");
            ask.Date = "2026-09-20";
            Expect("date asked", GlPnlCheck.VoucherDate(ask, "2026-09-15") == "2026-09-20");
            // 预演之外（DryRun 未开）带 exclude_existing：400。
            Expect("exclude dry only", Status(delegate { GlPnl.DryOnly(Plan(true).Ask); }) == 400);
            GlPnl.DryOnly(Plan(false).Ask);
        }

        // 生成之后：没有分录的组去掉；已有收入凭证时只留支出并列出已有的；一张都没有时 409（有跳过的列出原因）。
        static void CheckSettle()
        {
            GlPnlPlan plan = Plan(false);
            GlPnlVoucher empty = Expense("GL0000000000010");
            empty.Lines.Clear();
            plan.Vouchers.Add(empty);
            GlPnlCheck.Settle(plan);
            Expect("drop empty", All(plan.Vouchers.Count == 1, plan.Vouchers[0].Pack == GlTransferPnl.Income));
            plan = Plan(false);
            plan.Vouchers[0] = Expense("GL0000000000010");
            plan.Done.Add(new string[] { "转-355", "转", "355", GlTransferPnl.Income });
            GlPnlCheck.Settle(plan);
            Expect("complement", All(plan.Vouchers.Count == 1, plan.Base.Existing.Count == 1));
            plan = Plan(false);
            plan.Vouchers[0].Lines.Clear();
            Expect("zero", Status(delegate { GlPnlCheck.Settle(plan); }) == 409);
            CheckZeroLines();
            plan = Plan(false);
            plan.Pairs.Clear();
            plan.Vouchers.Clear();
            plan.Base.Skip("1", "801", "定义不完整（缺凭证类别、损益科目或本年利润科目）");
            string text = "";
            try
            {
                GlPnlCheck.Settle(plan);
            }
            catch (BridgeException ex)
            {
                text = ex.Message;
            }
            Expect("all skipped", text.StartsWith("未生成凭证：1 801 定义不完整", StringComparison.Ordinal));
        }

        // 分录全为零的组同没有分录（GlFx.Totals）：另一张有金额时去掉；都为零时 409「没有需要结转的金额」（同 12f4f11）。
        static void CheckZeroLines()
        {
            GlPnlPlan plan = Plan(false);
            GlPnlVoucher zero = Expense("GL0000000000010");
            zero.Lines[0].Debit = 0m;
            zero.Lines[1].Credit = 0m;
            plan.Vouchers.Add(zero);
            GlPnlCheck.Settle(plan);
            Expect("drop zero", All(plan.Vouchers.Count == 1, plan.Vouchers[0].Pack == GlTransferPnl.Income));
            plan.Vouchers[0].Lines[0].Debit = 0m;
            plan.Vouchers[0].Lines[1].Credit = 0m;
            Expect("both zero", Message(delegate { GlPnlCheck.Settle(plan); }) == "没有需要结转的金额");
            plan = Plan(false);
            plan.Vouchers[0] = zero;
            plan.Done.Add(new string[] { "转-355", "转", "355", GlTransferPnl.Income });
            Expect("zero complement", Message(delegate { GlPnlCheck.Settle(plan); }).EndsWith("没有缺的凭证需要补生成", StringComparison.Ordinal));
        }

        // 数据权限先于 409：第一张借贷不平、第二张有无权的部门 → 403（同 12f4f11 的 GlTransferPerm.Lines 在核对之前）。
        static void CheckPermFirst()
        {
            GlPnlPlan plan = Plan(false);
            plan.Vouchers[0].Lines[0].Aux[0] = "";
            plan.Vouchers[0].Lines[1].Credit = 100m;
            GlPnlVoucher second = Expense("GL0000000000010");
            second.Lines[1].Aux[0] = "D9";
            plan.Vouchers.Add(second);
            PermContext p = new PermContext();
            p.On.Add(PermObj.Department);
            p.Codes[PermObj.Department] = new HashSet<string>(new string[] { "D1" }, StringComparer.OrdinalIgnoreCase);
            plan.Base.Perm = p;
            Expect("perm first", Status(delegate { GlPnlCheck.CheckAll(null, plan); }) == 403);
            second.Lines[1].Aux[0] = "D1";
            Expect("then check", Status(delegate { GlPnlCheck.CheckAll(null, plan); }) == 409);
        }

        // 第二张出错：明确失败（409 等）说「没有保存」、补救同 12f4f11；它自己 504 时说「结果未知」，补救先核对它。
        static void CheckLater()
        {
            GlPnlPlan plan = Plan(false);
            plan.Vouchers[0].Rows = new List<Dictionary<string, object>>();
            plan.Vouchers[0].Rows.Add(Saved("801", "120", "0", GlTransferReq.PnlSign));
            plan.Vouchers.Add(Expense("GL0000000000010"));
            BridgeException no = GlPnl.Later(plan, 1, new BridgeException(409, "u8_rejected", "U8 拒绝"));
            Expect("later refused", All(no.Status == 504, no.Message.IndexOf("第 2 张未保存（U8 拒绝）", StringComparison.Ordinal) > 0,
                no.Message.IndexOf("未标记或不需补生成时", StringComparison.Ordinal) > 0, no.Message.IndexOf("结果未知", StringComparison.Ordinal) < 0));
            BridgeException unk = GlPnl.Later(plan, 1, new BridgeException(504, "outcome_unknown", "期间损益结转（支出）凭证可能已保存"));
            Expect("later unknown", All(unk.Status == 504, unk.Code == "outcome_unknown",
                unk.Message.StartsWith("结转凭证已保存（转-198），第 2 张结果未知（", StringComparison.Ordinal),
                unk.Message.IndexOf("未保存（", StringComparison.Ordinal) < 0,
                unk.Message.IndexOf("gl/vouchers/load", StringComparison.Ordinal) > 0,
                unk.Message.IndexOf("voucher.out_no", StringComparison.Ordinal) > 0,
                unk.Message.IndexOf("核对结果未知的那张", StringComparison.Ordinal) > 0));
        }

        // U8 结转前的提示：去掉末尾的问句；与保存后的提示用「；」相连。
        static void CheckNotice()
        {
            Expect("notice", GlPnlNet.NoticeText("9月之前有未记账凭证,是否继续结转?") == "9月之前有未记账凭证");
            Expect("notice none", GlPnlNet.NoticeText(null) == "");
            Expect("join", All(GlPnl.Join("a", "b") == "a；b", GlPnl.Join("", "b") == "b", GlPnl.Join("a", "") == "a"));
        }

        static void CheckRegistry()
        {
            // 同 12f4f11：没有 confirm_unposted、没有单独的权限规则（只要 GL0201）。
            Expect("spec", All(Array.IndexOf(GlTransferReq.PnlSpec, "confirm_unposted") < 0,
                PermRegistry.ForKey("write:gl:transfer:pnl") == null));
            Expect("dry", DryRunModes.Lookup("gl/transfer/pnl", "", "", "") == DryRunModes.Validate);
        }

        static Dictionary<string, object> Saved(string account, string md, string mc, string outSign)
        {
            return Saved(account, md, mc, outSign, "");
        }

        static Dictionary<string, object> Saved(string account, string md, string mc, string outSign, string dept)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["inid"] = "1";
            row["csign"] = "转";
            row["ino_id"] = "198";
            row["ccode"] = account;
            row["md"] = md;
            row["mc"] = mc;
            row["cdept_id"] = dept;
            row["cpzchcode"] = "H1";
            row["coutsign"] = outSign;
            row["cdigest"] = GlTransferReq.PnlDigest;
            return row;
        }

        // 全部为真（不用 &&，免得测试函数的圈复杂度超限）。
        static bool All(params bool[] checks)
        {
            return Array.IndexOf(checks, false) < 0;
        }

        static int Status(Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
            return 0;
        }

        static string Message(Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex.Message;
            }
            return "";
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("glpnl " + name);
            }
        }
    }
}
