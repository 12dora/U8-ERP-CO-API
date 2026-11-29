using System;
using System.Collections.Generic;

namespace U8Co
{
    // 期间损益结转的定义（GL_bautotran.itype=30）：每个转账序号两行，inid=1 是损益科目、inid=2 是本年利润科目。
    // 分录由 U8 生成（GlPnlNet：BalanceRule.GetSyJZCreateData），桥只挑出完整的定义对、按收入 / 支出分组传给它（GlPnlCheck.Groups）：
    // 缺类别或科目、科目不存在或不是末级、本年利润科目带辅助核算、损益科目重复定义的跳过，写进 skipped（同 12f4f11，不传给 U8）。
    internal static class GlTransferPnl
    {
        const string DefSql = "SELECT * FROM GL_bautotran WHERE itype=30";
        const int MaxDefs = 10000;
        // 凭证的类：贷方性质的损益科目（收入）一张、借方性质的（支出）一张。
        internal const string Income = "income";
        internal const string Expense = "expense";

        public static List<string[]> Load(object conn, GlTransferPlan plan, GlTransferCodes codes)
        {
            return Pairs(Rows.Query(conn, DefSql, new object[0], MaxDefs), plan, codes);
        }

        // 每个转账序号 → {序号, 类别, 损益科目, 本年利润科目}，按序号排序；不合格的写进 skipped。
        internal static List<string[]> Pairs(List<Dictionary<string, object>> rows, GlTransferPlan plan, GlTransferCodes codes)
        {
            Dictionary<string, string[]> map = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (Dictionary<string, object> raw in rows)
            {
                GlTransferDef def = GlTransferDef.Of(raw);
                string[] pair;
                if (!map.TryGetValue(def.TranId, out pair))
                {
                    pair = new string[] { def.TranId, def.Sign, "", "" };
                    map[def.TranId] = pair;
                }
                if (def.Inid == 1 || def.Inid == 2)
                {
                    pair[def.Inid + 1] = def.Code;
                }
            }
            List<string> ids = new List<string>(map.Keys);
            ids.Sort(GlTransferDef.Order);
            List<string[]> list = new List<string[]>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in ids)
            {
                string[] pair = map[id];
                string why = Problem(pair, codes, seen);
                if (why != null)
                {
                    plan.Skip(pair[0], pair[2], why);
                    continue;
                }
                seen.Add(pair[2]);
                list.Add(pair);
            }
            return list;
        }

        static string Problem(string[] pair, GlTransferCodes codes, HashSet<string> seen)
        {
            if (pair[1].Length == 0 || pair[2].Length == 0 || pair[3].Length == 0)
            {
                return "定义不完整（缺凭证类别、损益科目或本年利润科目）";
            }
            if (!codes.Leaf(pair[2]))
            {
                return "损益科目不存在或不是末级科目";
            }
            if (!codes.Leaf(pair[3]))
            {
                return "本年利润科目 " + pair[3] + " 不存在或不是末级科目";
            }
            if (GlTransferCodes.Any(codes.Dims(pair[3])))
            {
                return "本年利润科目 " + pair[3] + " 带辅助核算，桥暂不支持";
            }
            return seen.Contains(pair[2]) ? "损益科目重复定义" : null;
        }

        // GetSyJZCreateData 的科目参数：每对 "损益科目,本年利润科目"（同 U8 界面选中的行）。
        internal static string[] Codes(List<string[]> pairs)
        {
            string[] codes = new string[pairs.Count];
            for (int i = 0; i < pairs.Count; i++)
            {
                codes[i] = pairs[i][2] + "," + pairs[i][3];
            }
            return codes;
        }
    }

    // 结转分录行。
    internal static class GlTransferLines
    {
        // aux 下标同 GlTransferBal.AuxCols；null 为不带辅助项。
        public static GlLine Line(string account, string digest, bool debit, decimal amount, string[] aux)
        {
            GlLine line = new GlLine();
            line.Account = account;
            line.Digest = digest;
            line.Debit = debit ? amount : 0;
            line.Credit = debit ? 0 : amount;
            string[] a = aux ?? new string[6];
            line.Dept = a[0] ?? "";
            line.Person = a[1] ?? "";
            line.Customer = a[2] ?? "";
            line.Supplier = a[3] ?? "";
            line.ItemClass = a[4] ?? "";
            line.Item = a[5] ?? "";
            line.Settle = "";
            line.DocNo = "";
            line.DocDate = "";
            line.Currency = "";
            return line;
        }
    }
}
