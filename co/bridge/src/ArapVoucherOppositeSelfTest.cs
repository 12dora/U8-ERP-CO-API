using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的对方分录反向列示（opposite_accounts，ArapVoucherOpposite）：请求校验、换方向取负、位置与合并不变、
    // 没有对方分录的科目 400、重做沿用原凭证方向与认回、按单据切分。不连库、不建 COM。
    internal static class ArapVoucherOppositeSelfTest
    {
        const string Note = "{\"flag\":\"AR\",\"type\":\"ar_bill\",\"id\":5";

        public static void Run()
        {
            CheckParse();
            CheckApply();
            CheckPayable();
            CheckSameAccount();
            CheckUsed();
            CheckPartition();
            CheckRedo();
        }

        static void CheckParse()
        {
            VoucherAsk ask = ArapVoucherReq.Parse(Body(Note + ",\"opposite_accounts\":[\" 640101 \",\"660101\"]}"));
            Expect("op parse", string.Join(",", ask.Opposite.Codes.ToArray()) == "640101,660101" && ask.BridgeOnly && !ask.Opposite.Kept);
            VoucherAsk none = ArapVoucherReq.Parse(Body(Note + ",\"opposite_accounts\":null}"));
            Expect("op none", none.Opposite == null && !none.BridgeOnly);
            Expect("op fields", Array.IndexOf(Requests.RouteFields(Requests.ArapVoucherPath), ArapVoucherOpposite.Field) >= 0
                && Array.IndexOf(Requests.RouteFields(Requests.ArapVoucherRedoPath), ArapVoucherOpposite.Field) >= 0);
            Bad("op text", Note + ",\"opposite_accounts\":\"640101\"}", "opposite_accounts");
            Bad("op empty", Note + ",\"opposite_accounts\":[]}", "opposite_accounts");
            Bad("op number", Note + ",\"opposite_accounts\":[\"640101\",6601]}", "opposite_accounts.1");
            Bad("op space", Note + ",\"opposite_accounts\":[\"64 01\"]}", "opposite_accounts.0");
            Bad("op twice", Note + ",\"opposite_accounts\":[\"640101\",\"640101 \"]}", "opposite_accounts.1");
            Bad("op receipt", "{\"flag\":\"AR\",\"type\":\"ar_receipt\",\"id\":5,\"opposite_accounts\":[\"640101\"]}", "opposite_accounts");
            Bad("op engine", Note + ",\"opposite_accounts\":[\"640101\"],\"use_engine\":true}", "use_engine");
            string redo = "{\"flag\":\"AR\",\"type\":\"ar_bill\",\"pz_id\":\"AR0000000000001\",\"opposite_accounts\":[\"640101\"]";
            Expect("op redo parse", ArapVoucherRedoReq.Parse(Body(redo + "}")).Opposite.Has("640101"));
            Bad("op redo repair", redo + ",\"repair\":true}", "repair");
        }

        // 应收 150；对方 640101 两行 60 + 40、660101 一行 30、605101 一行 20。640101、660101 换到借方：合并成一条 -100，位置不变。
        static List<VoucherRow> NoteRows(string opposite)
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row("112201", true, 150m, ArapVoucherBuild.DwPart));
            rows.Add(Row("640101", false, 60m, ArapVoucherBuild.OppPart));
            rows.Add(Row("640101", false, 40m, ArapVoucherBuild.OppPart));
            rows.Add(Row("605101", false, 20m, ArapVoucherBuild.OppPart));
            rows.Add(Row("660101", false, 30m, ArapVoucherBuild.OppPart));
            ArapVoucherOpposite.Apply(Set(opposite), rows);
            return ArapVoucherPlan.Order(ArapVoucherPlan.Merge(rows));
        }

        static void CheckApply()
        {
            List<VoucherRow> plain = NoteRows("");
            Expect("op off", Shape(plain) == "112201 150/0,640101 0/100,605101 0/20,660101 0/30");
            List<VoucherRow> rows = NoteRows("640101,660101");
            ArapVoucherPlan.Balance(rows);
            Expect("op on (" + Shape(rows) + ")", Shape(rows) == "112201 150/0,640101 -100/0,605101 0/20,660101 -30/0");
            Expect("op fc qty", rows[1].Line.Fc == -20m && rows[1].Line.Qty == -4m && rows[2].Line.Fc == 4m);
            List<VoucherRow> all = NoteRows("640101,660101,605101");
            ArapVoucherPlan.Balance(all);
            Expect("op all", Shape(all) == "112201 150/0,640101 -100/0,605101 -20/0,660101 -30/0");
        }

        // 应付：对方在借方，换到贷方取负；红字（负数）换方向后是正数。
        static void CheckPayable()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row("660101", true, 80m, ArapVoucherBuild.OppPart));
            rows.Add(Row("630101", true, -30m, ArapVoucherBuild.OppPart));
            rows.Add(Row("220201", false, 50m, ArapVoucherBuild.DwPart));
            ArapVoucherOpposite.Apply(Set("630101"), rows);
            rows = ArapVoucherPlan.Order(ArapVoucherPlan.Merge(rows));
            ArapVoucherPlan.Balance(rows);
            Expect("op ap (" + Shape(rows) + ")", Shape(rows) == "660101 80/0,630101 0/30,220201 0/50");
        }

        // 对方科目与往来科目相同：只换对方分录，不和往来分录合并、不影响回写用的往来行。
        static void CheckSameAccount()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row("112201", true, 100m, ArapVoucherBuild.DwPart));
            rows.Add(Row("112201", false, 100m, ArapVoucherBuild.OppPart));
            ArapVoucherOpposite.Apply(Set("112201"), rows);
            rows = ArapVoucherPlan.Order(ArapVoucherPlan.Merge(rows));
            Expect("op same account", Shape(rows) == "112201 100/0,112201 -100/0" && rows[0].Marked && !rows[1].Marked);
        }

        static void CheckUsed()
        {
            OppositeSet set = Set("640101,660199");
            ArapVoucherOpposite.Apply(set, new List<VoucherRow> { Row("640101", false, 10m, ArapVoucherBuild.OppPart),
                Row("660199", true, 10m, ArapVoucherBuild.DwPart) });
            try
            {
                ArapVoucherOpposite.CheckUsed(set);
            }
            catch (BridgeException ex)
            {
                Expect("op unused (" + ex.Field + ")", ex.Status == 400 && ex.Field == "opposite_accounts.1");
                set.Kept = true;
                ArapVoucherOpposite.CheckUsed(set);
                return;
            }
            throw new InvalidOperationException("op unused");
        }

        // 两张应收单 150、70：换了方向的分录在贷方那一段里，仍按单据顺序切得开；金额对不上切不开。应付同理（在借方那一段）。
        static void CheckPartition()
        {
            List<decimal> two = new List<decimal> { 150m, 70m };
            Expect("op part", Parts(two, "150/0,70/0,-100/0,0/50,-70/0") == "0,1,0,0,1");
            Expect("op part ap", Parts(two, "50/0,0/-100,70/0,0/150,0/70") == "0,0,1,0,1");
            Expect("op part off", Parts(two, "150/0,70/0,-100/0,0/40,-70/0") == null && Parts(two, "150/0,70/0,100/0,0/50,-70/0") == null);
        }

        static string Parts(List<decimal> totals, string rows)
        {
            List<int> bills = ArapVoucherRedoNorm.Partition(Redo(rows, ""), totals);
            return bills == null ? null : string.Join(",", bills.ConvertAll<string>(delegate(int b) { return b.ToString(); }).ToArray());
        }

        // 原凭证的 640101 在借方负数：沿用、认回贷方；两边都有的科目不沿用；收付款单不看。
        // 给了 opposite_accounts 换方向时借贷合计同增同减，不变量通过；没给而方向变了仍拒绝。
        static void CheckRedo()
        {
            List<RedoRow> before = Redo("150/0,-100/0,0/50", "AR");
            Expect("op keep", string.Join(",", ArapVoucherOpposite.Keep(before, "ar_bill").Codes.ToArray()) == "A1"
                && ArapVoucherOpposite.Keep(before, "ar_receipt") == null);
            Expect("op ruled", Amounts(ArapVoucherOpposite.Ruled(before, "ar_bill")) == "150/0,0/100,0/50" && before[1].Debit == -100m);
            before[2].Account = "A1";
            Expect("op keep both sides", ArapVoucherOpposite.Keep(before, "ar_bill") == null);
            RedoWork work = new RedoWork();
            work.Ask = new VoucherRedoAsk();
            work.Ask.Kind = "ar_bill";
            work.Ask.Opposite = Set("A1");
            work.Before = Redo("150/0,0/100,0/50", "AR");
            work.After = Redo("150/0,-100/0,0/50", "");
            work.Plan = new VoucherPlan();
            work.Plan.Controls[1] = "AR";
            Expect("op redo turned", ArapVoucherRedoCheck.Check(work, null) == null);
            work.Ask.Opposite = null;
            Expect("op redo unasked", ArapVoucherRedoCheck.Check(work, null) == "借贷合计与原凭证不同");
        }

        // "借/贷,…" → 分录；科目 A0、A1……，第一行的受控系统是 control。
        static List<RedoRow> Redo(string text, string control)
        {
            List<RedoRow> rows = new List<RedoRow>();
            foreach (string one in text.Split(','))
            {
                RedoRow row = new RedoRow();
                row.Entry = rows.Count + 1;
                row.Account = "A" + rows.Count.ToString();
                row.Debit = decimal.Parse(one.Split('/')[0]);
                row.Credit = decimal.Parse(one.Split('/')[1]);
                row.Other = rows.Count == 0 ? control : "";
                rows.Add(row);
            }
            return rows;
        }

        static string Amounts(List<RedoRow> rows)
        {
            return string.Join(",", rows.ConvertAll<string>(delegate(RedoRow r) { return Pair(r.Debit, r.Credit); }).ToArray());
        }

        static string Shape(List<VoucherRow> rows)
        {
            return string.Join(",", rows.ConvertAll<string>(delegate(VoucherRow r)
            {
                return r.Line.Account + " " + Pair(r.Line.Debit, r.Line.Credit);
            }).ToArray());
        }

        static string Pair(decimal debit, decimal credit)
        {
            return debit.ToString("0.##") + "/" + credit.ToString("0.##");
        }

        static OppositeSet Set(string codes)
        {
            OppositeSet set = new OppositeSet();
            set.Codes.AddRange(codes.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            return set;
        }

        // 原币 = 金额 / 5，数量每行 2（只看符号是否跟着换）。
        static VoucherRow Row(string account, bool debit, decimal amount, string kind)
        {
            VoucherPart part = new VoucherPart();
            part.Account = account;
            part.Debit = debit;
            part.Amount = amount;
            part.Kind = kind;
            part.Qty = 2m;
            Dictionary<string, object> acct = new Dictionary<string, object>();
            acct["ccode"] = account;
            acct["cmeasure"] = "KG";
            GlLine line = ArapVoucherLines.NewLine(part);
            line.Fc = amount / 5m;
            return ArapVoucherLines.Row(part, line, acct);
        }

        static Dictionary<string, object> Body(string text)
        {
            return Json.Parse(Encoding.UTF8.GetBytes(text));
        }

        static void Bad(string name, string text, string field)
        {
            try
            {
                if (text.Contains("pz_id"))
                {
                    ArapVoucherRedoReq.Parse(Body(text));
                }
                else
                {
                    ArapVoucherReq.Parse(Body(text));
                }
            }
            catch (BridgeException ex)
            {
                Expect(name + " (" + ex.Field + ")", ex.Status == 400 && ex.Field == field);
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
