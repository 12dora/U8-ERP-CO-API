using System;
using System.Collections.Generic;

namespace U8Co
{
    // 认出的现在的收入科目。Map：发票行 → 科目，含按表体顺序配对的可互换行；Pooled：落在几个科目上的可互换行（每组行号），
    // 这些行合起来在哪些科目上是凭证上的事实，哪行是哪个科目只是按表体顺序的配对。
    internal sealed class RedoCurrent
    {
        public Dictionary<int, string> Map = new Dictionary<int, string>();
        public List<int[]> Pooled = new List<int[]>();
    }

    // 凭证重做沿用现在的收入科目（ArapVoucherRedoKeep）里按金额分发票行：把发票行正好分满到收入行上，每种分法都落在同一科目才算认出。
    // 金额、数量都相同的发票行算一组可互换的行（同一存货；落在不核算存货的科目上时分录不带存货，不论存货），组内只按表体顺序对
    // 分录顺序搜一种配对（一行都不改时组内怎么配凭证都一样）；分法不唯一、分不满、金额不是正数、行太多（超过 12 行或搜索超过 2 万步）都认不出
    // （进 reset_lines，不会悄悄换成别的科目）。一组可互换的行落在几个科目上时（合并凭证里配对与凭证上的不一定相同），
    // 这组记进 Pooled：都不改时按配对沿用（凭证不变），改了其中一行其余各行进 reset_lines（Overrides）。
    internal static partial class ArapVoucherRedoKeep
    {
        const int SolveMax = 12;
        const int Budget = 20000;

        // 把发票行按金额分到收入行上，认得出的（每种分法都落在同一科目）记进 Map：同一存货对项目是该存货的收入行（ByAmounts），
        // 存货对不上的对没对上存货的收入行（Fill）。
        // 一组可互换的行有一行认不出就整组认不出（配对只在组内）；整组落在几个科目上记进 Pooled。
        static void Assign(List<RedoLine> lines, List<RedoRow> rows, RedoCurrent into, bool debitSide)
        {
            decimal[] amounts = lines.ConvertAll<decimal>(delegate(RedoLine l) { return l.Amount; }).ToArray();
            decimal[] totals = rows.ConvertAll<decimal>(delegate(RedoRow r) { return debitSide ? r.Debit : r.Credit; }).ToArray();
            string[] accounts = rows.ConvertAll<string>(delegate(RedoRow r) { return r.Account; }).ToArray();
            int[] classes = Classes(lines);
            string[] found = Solve(amounts, classes, totals, accounts);
            for (int c = 0; c < lines.Count; c++)
            {
                List<int> members = Members(classes, c);
                if (members.Count == 0 || members.Exists(delegate(int i) { return found[i] == null; }))
                {
                    continue;
                }
                foreach (int i in members)
                {
                    into.Map[lines[i].Id] = found[i];
                }
                if (members.Exists(delegate(int i) { return !Same(found[i], found[members[0]]); }))
                {
                    into.Pooled.Add(members.ConvertAll<int>(delegate(int i) { return lines[i].Id; }).ToArray());
                }
            }
        }

        // 类号是 c 的发票行下标（Classes 的类号是该类第一行的下标）。
        static List<int> Members(int[] classes, int c)
        {
            List<int> members = new List<int>();
            for (int i = 0; i < classes.Length; i++)
            {
                if (classes[i] == c)
                {
                    members.Add(i);
                }
            }
            return members;
        }

        // 给了其中一行的可互换组，其余没给的行（Overrides 放进 reset）。
        static HashSet<int> Broken(Dictionary<int, string> given, List<int[]> pooled)
        {
            HashSet<int> broken = new HashSet<int>();
            foreach (int[] ids in pooled)
            {
                if (Array.Exists(ids, delegate(int id) { return given.ContainsKey(id); }))
                {
                    broken.UnionWith(Array.FindAll(ids, delegate(int id) { return !given.ContainsKey(id); }));
                }
            }
            return broken;
        }

        // 响应的 pooled_accounts：[{lines:[发票行 id], accounts:[科目]}]，这些行（金额、数量相同）合起来在这些科目上
        // （每行一个，按科目排序），哪行是哪个科目分不出。
        public static List<object> PooledView(Dictionary<int, string> current, List<int[]> pooled)
        {
            List<object> view = new List<object>();
            foreach (int[] ids in pooled)
            {
                List<string> accounts = new List<string>();
                foreach (int id in ids)
                {
                    accounts.Add(current[id]);
                }
                accounts.Sort(StringComparer.Ordinal);
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["lines"] = new List<object>(Array.ConvertAll<int, object>(ids, delegate(int id) { return id; }));
                one["accounts"] = accounts.ConvertAll<object>(delegate(string a) { return a; });
                view.Add(one);
            }
            return view;
        }

        // 存货对不上的发票行（科目不核算存货）按金额分到该发票没对上存货的收入行上：这些收入行都不带项目时才分
        // （带了别的存货的行不是这些发票行的），要正好分满；这些收入行里还装着按存货对上的发票行的金额（拆到不核算存货的科目上）
        // 时分不满，认不出。
        static void Fill(List<RedoLine> loose, List<RedoRow> rest, RedoCurrent found, bool debitSide)
        {
            if (rest.Count == 0 || rest.Exists(delegate(RedoRow r) { return r.Item.Length > 0; }))
            {
                return;
            }
            Assign(loose, rest, found, debitSide);
        }

        // 可互换的发票行同一类号：金额、数量都相同。
        static int[] Classes(List<RedoLine> group)
        {
            int[] classes = new int[group.Count];
            for (int i = 0; i < group.Count; i++)
            {
                classes[i] = i;
                for (int j = 0; j < i; j++)
                {
                    if (group[j].Amount == group[i].Amount && group[j].Qty == group[i].Qty)
                    {
                        classes[i] = classes[j];
                        break;
                    }
                }
            }
            return classes;
        }

        sealed class Search
        {
            public decimal[] Amounts;
            public int[] Classes;
            public decimal[] Left;
            public string[] Accounts;
            public int[] Pick;
            // 每个发票行在全部分法里落到的科目；不同分法落到不同科目记空串。
            public string[] Seen;
            public int Budget;
        }

        // 把发票行（amounts，classes 相同的行可互换）分到分录（totals、accounts，按分录顺序）上，每条分录正好分满。
        // 返回每个发票行在全部分法里一致的科目，不一致、没有分法或行太多（超过 SolveMax 行、搜索超过 Budget 步）为 null；
        // 有金额不是正数时全为 null（Walk 按「分录剩余不够就跳过」剪枝，只对正数成立）。
        internal static string[] Solve(decimal[] amounts, int[] classes, decimal[] totals, string[] accounts)
        {
            Search s = new Search();
            s.Amounts = amounts;
            s.Classes = classes;
            s.Left = (decimal[])totals.Clone();
            s.Accounts = accounts;
            s.Pick = new int[amounts.Length];
            s.Seen = new string[amounts.Length];
            s.Budget = Budget;
            string[] found = new string[amounts.Length];
            if (amounts.Length > SolveMax || Array.Exists(amounts, delegate(decimal a) { return a <= 0; }) || !Walk(s, 0))
            {
                return found;
            }
            for (int i = 0; i < amounts.Length; i++)
            {
                found[i] = s.Seen[i] != null && s.Seen[i].Length > 0 ? s.Seen[i] : null;
            }
            return found;
        }

        // 第 i 个发票行起的分法；搜索步数用完返回 false。
        static bool Walk(Search s, int i)
        {
            if (--s.Budget < 0)
            {
                return false;
            }
            if (i == s.Amounts.Length)
            {
                Record(s);
                return true;
            }
            for (int j = Start(s, i); j < s.Left.Length; j++)
            {
                if (s.Left[j] < s.Amounts[i])
                {
                    continue;
                }
                s.Left[j] -= s.Amounts[i];
                s.Pick[i] = j;
                bool going = Walk(s, i + 1);
                s.Left[j] += s.Amounts[i];
                if (!going)
                {
                    return false;
                }
            }
            return true;
        }

        // 同类的发票行只按分录顺序不减地分（互换得到的分法不再重复搜）：从上一个同类行分到的分录起。
        static int Start(Search s, int i)
        {
            for (int k = i - 1; k >= 0; k--)
            {
                if (s.Classes[k] == s.Classes[i])
                {
                    return s.Pick[k];
                }
            }
            return 0;
        }

        static void Record(Search s)
        {
            foreach (decimal left in s.Left)
            {
                if (left != 0)
                {
                    return;
                }
            }
            int[] pick = Canonical(s.Pick, s.Classes);
            for (int k = 0; k < pick.Length; k++)
            {
                string account = s.Accounts[pick[k]];
                s.Seen[k] = s.Seen[k] == null || Same(s.Seen[k], account) ? account : "";
            }
        }

        // 同类（可互换）的发票行按表体顺序对上分录顺序：互换同类行得到的分法算同一种。
        static int[] Canonical(int[] pick, int[] classes)
        {
            int[] result = (int[])pick.Clone();
            for (int i = 0; i < result.Length; i++)
            {
                for (int j = i + 1; j < result.Length; j++)
                {
                    if (classes[j] == classes[i] && result[j] < result[i])
                    {
                        int keep = result[i];
                        result[i] = result[j];
                        result[j] = keep;
                    }
                }
            }
            return result;
        }
    }
}
