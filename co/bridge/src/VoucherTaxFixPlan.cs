using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售发票行税额拆分修正（vouchers/tax_fix）的请求、状态判断与逐行计划。纯计算，不连库（自检直接调用）。
    internal sealed class TaxFixLine
    {
        // 发票行主键 SaleBillVouchs.AutoID。
        public int Id;
        // 请求的新无税金额与 expect 里的当前无税金额。
        public decimal Money;
        public decimal Expect;
        // 当前值（读自发票行，2 位）。
        public decimal Sum;
        public decimal NatSum;
        public decimal OldMoney;
        public decimal OldTax;
        public decimal OldNatMoney;
        public decimal OldNatTax;
        // 计划值。
        public decimal NewTax;
        public decimal NewNatMoney;
        public decimal NewNatTax;
        public bool Changes;
    }

    internal sealed class TaxFixAsk
    {
        public int Id;
        public List<TaxFixLine> Lines = new List<TaxFixLine>();
    }

    internal static class TaxFixPlan
    {
        // 发票状态（表头一行 + 是否已有应收明细）：只修蓝字、未作废、未应收审核、没有应收明细、表体没有凭证线索号 / 凭证号的发票；
        // 复核与否都可以。不符 409 state_mismatch，消息写明当前状态。
        internal static void CheckState(Dictionary<string, object> head, bool hasArDetail)
        {
            if (GlSql.Bit(head, "red"))
            {
                throw State("红字销售发票不能修正税额");
            }
            if (GlSql.Col(head, "invalider").Length > 0)
            {
                throw State("发票已作废，不能修正税额");
            }
            string verifier = GlSql.Col(head, "ar_verifier");
            if (verifier.Length > 0)
            {
                throw State("发票已应收审核（审核人 " + verifier + "），不能修正税额，先在应收系统弃审");
            }
            if (hasArDetail)
            {
                throw State("发票已有应收明细（已应收审核或已制单），不能修正税额");
            }
            if (GlSql.Int(head, "vouchered") > 0)
            {
                throw State("发票行已有凭证线索号或凭证号（已制单），不能修正税额");
            }
            if (Rate(head) <= 0)
            {
                throw State("发票表头汇率为空或不大于 0，不能计算本币金额");
            }
        }

        // 表头汇率；读不出为 0。
        internal static decimal Rate(Dictionary<string, object> head)
        {
            decimal rate;
            if (!decimal.TryParse(GlSql.Col(head, "rate"), NumberStyles.Float, CultureInfo.InvariantCulture, out rate))
            {
                return 0;
            }
            return rate;
        }

        // 表头单据日期（yyyy-MM-dd）；缺失或格式无效返回 null（由 SalePeriodGate 按已结账拒绝）。
        internal static string HeadDate(Dictionary<string, object> head)
        {
            return DocMonthDates.Day(GlSql.Col(head, "ddate"));
        }

        // 读到的行（id → 行）填进请求行，核对取值范围，算出计划，再核对 expect。行不属于这张发票 400；无税金额超出范围、
        // 或按汇率算出的本币无税金额超出本币价税合计 400；有行要写时，请求的每一行 expect 都必须等于当前值，否则 409
        // expect_mismatch（一次列出全部不符的行）。所有行四列都已是目标值时不写、不看 expect：同一请求重发（含首次结果未知
        // 后的重试）得到 changed=false。
        internal static void Fill(TaxFixAsk ask, Dictionary<int, Dictionary<string, object>> rows, decimal rate)
        {
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                TaxFixLine line = ask.Lines[i];
                Dictionary<string, object> row;
                if (!rows.TryGetValue(line.Id, out row))
                {
                    throw ArcReq.Bad("发票行 " + Int(line.Id) + " 不属于这张发票", FieldPath.Join(FieldPath.Item("lines", i), "id"));
                }
                Read(line, row);
                CheckRange(line, i);
                Plan(line, rate);
                CheckNatRange(line, i);
            }
            if (Changing(ask).Count > 0)
            {
                CheckExpect(ask);
            }
        }

        static void CheckExpect(TaxFixAsk ask)
        {
            List<string> bad = new List<string>();
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                TaxFixLine line = ask.Lines[i];
                if (line.OldMoney != line.Expect)
                {
                    bad.Add("行 " + Int(line.Id) + " 无税金额期望 " + Amount(line.Expect) + "，实际 " + Amount(line.OldMoney));
                }
            }
            if (bad.Count > 0)
            {
                throw new BridgeException(409, "expect_mismatch", "发票行与 expect 不符：" + string.Join("；", bad.ToArray()));
            }
        }

        static void Read(TaxFixLine line, Dictionary<string, object> row)
        {
            line.Sum = GlSql.Money(row, "isum");
            line.NatSum = GlSql.Money(row, "inatsum");
            line.OldMoney = GlSql.Money(row, "imoney");
            line.OldTax = GlSql.Money(row, "itax");
            line.OldNatMoney = GlSql.Money(row, "inatmoney");
            line.OldNatTax = GlSql.Money(row, "inattax");
        }

        // 价税合计为正：0 ≤ 无税金额 ≤ 价税合计；为负对称；为 0 时只能是 0。
        internal static void CheckRange(TaxFixLine line, int index)
        {
            decimal low = Math.Min(0m, line.Sum);
            decimal high = Math.Max(0m, line.Sum);
            if (line.Money < low || line.Money > high)
            {
                throw ArcReq.Bad("行 " + Int(line.Id) + " 的无税金额必须在 0 与价税合计 " + Amount(line.Sum) + " 之间",
                    FieldPath.Join(FieldPath.Item("lines", index), "imoney"));
            }
        }

        // 计划的本币无税金额也须在 0 与本币价税合计之间（外币按汇率取整后可能越界），否则 400。
        internal static void CheckNatRange(TaxFixLine line, int index)
        {
            if (line.NewNatMoney < Math.Min(0m, line.NatSum) || line.NewNatMoney > Math.Max(0m, line.NatSum))
            {
                throw ArcReq.Bad("行 " + Int(line.Id) + " 按汇率算出的本币无税金额 " + Amount(line.NewNatMoney) + " 超出本币价税合计 "
                    + Amount(line.NatSum), FieldPath.Join(FieldPath.Item("lines", index), "imoney"));
            }
        }

        // 税额 = 价税合计 − 无税金额；本币无税金额 = 无税金额 × 汇率（2 位，四舍五入），本币税额 = 本币价税合计 − 本币无税金额。
        internal static void Plan(TaxFixLine line, decimal rate)
        {
            line.NewTax = line.Sum - line.Money;
            line.NewNatMoney = rate == 1m ? line.Money : decimal.Round(line.Money * rate, 2, MidpointRounding.AwayFromZero);
            line.NewNatTax = line.NatSum - line.NewNatMoney;
            line.Changes = line.Money != line.OldMoney || line.NewTax != line.OldTax
                || line.NewNatMoney != line.OldNatMoney || line.NewNatTax != line.OldNatTax;
        }

        // 回读的一行是否等于计划（四列都按 2 位比较；价税合计、本币价税合计不得变）。
        internal static bool Same(TaxFixLine line, Dictionary<string, object> row)
        {
            return row != null && GlSql.Money(row, "imoney") == line.Money && GlSql.Money(row, "itax") == line.NewTax
                && GlSql.Money(row, "inatmoney") == line.NewNatMoney && GlSql.Money(row, "inattax") == line.NewNatTax
                && GlSql.Money(row, "isum") == line.Sum && GlSql.Money(row, "inatsum") == line.NatSum;
        }

        // 需要写的行（已是目标值的行跳过）。
        internal static List<TaxFixLine> Changing(TaxFixAsk ask)
        {
            List<TaxFixLine> list = new List<TaxFixLine>();
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                if (ask.Lines[i].Changes)
                {
                    list.Add(ask.Lines[i]);
                }
            }
            return list;
        }

        // 一行的响应：id、changed、before / after（imoney、itax、inatmoney、inattax）。
        internal static Dictionary<string, object> Map(TaxFixLine line)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["id"] = line.Id;
            map["changed"] = line.Changes;
            map["before"] = Four(line.OldMoney, line.OldTax, line.OldNatMoney, line.OldNatTax);
            map["after"] = line.Changes ? Four(line.Money, line.NewTax, line.NewNatMoney, line.NewNatTax)
                : Four(line.OldMoney, line.OldTax, line.OldNatMoney, line.OldNatTax);
            return map;
        }

        static Dictionary<string, object> Four(decimal money, decimal tax, decimal natMoney, decimal natTax)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["imoney"] = money;
            map["itax"] = tax;
            map["inatmoney"] = natMoney;
            map["inattax"] = natTax;
            return map;
        }

        internal static string Amount(decimal value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        static BridgeException State(string message)
        {
            return new BridgeException(409, "state_mismatch", message);
        }
    }
}
