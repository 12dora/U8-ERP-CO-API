using System;
using System.Collections.Generic;

namespace U8Co
{
    // 凭证重做认每行发票现在的收入分录摘要（ArapVoucherRedoKeep.CurrentDigests）：把一张发票的全部发票行（有收入分录的行）分到它的
    // 全部收入分录上，每条分录的贷方正好等于分给它的行的金额合计；一行只能落在科目相符（该行认得出现在的科目时）、项目为空或是该行
    // 存货的分录上。每种分法里一行落在的分录摘要都相同才算认出这一行；没有分法、超过 SolveMax 行或 Budget 步就一行也不认。
    // 存货、金额、可落的分录都相同的行可以互换：只按表体顺序搜一种（不重复计数），这组行落在的分录摘要不同时整组认不出
    // （分不出哪行是哪条分录，不按金额或顺序硬配）。
    // 剪枝：行和分录按「能落」连成互不相干的几组（科目带存货项目时就是按存货分组），各组单独搜、步数合计；行按金额从大到小放；
    // 每放一行查每条分录剩下没分满的金额不超过后面还能落到它上面的行的金额合计，否则回头。
    internal sealed class ArapVoucherRedoDigestSolve
    {
        const int SolveMax = 12;
        const int Budget = 20000;

        readonly List<RedoLine> lines;
        readonly List<RedoRow> rows;
        readonly bool[,] fits;
        readonly int[] peer;
        readonly decimal[] left;
        readonly int[] at;
        // reach[i, e]：第 i 行及之后能落在分录 e 上的行的金额合计。
        readonly decimal[,] reach;
        // 各组共用的步数（[0]）。
        readonly int[] steps;
        bool over;
        int found;
        // 发票行 id → 各分法里一致的摘要；null 表示有分法不一致。
        readonly Dictionary<int, string> seen = new Dictionary<int, string>();

        ArapVoucherRedoDigestSolve(List<RedoLine> lines, List<string> accounts, List<RedoRow> rows, int[] steps, bool debitSide)
        {
            this.lines = lines;
            this.rows = rows;
            this.steps = steps;
            fits = new bool[lines.Count, rows.Count];
            for (int i = 0; i < lines.Count; i++)
            {
                for (int e = 0; e < rows.Count; e++)
                {
                    fits[i, e] = Fits(lines[i], accounts[i], rows[e]);
                }
            }
            peer = Peers(lines, rows.Count, fits);
            left = rows.ConvertAll<decimal>(delegate(RedoRow r) { return debitSide ? r.Debit : r.Credit; }).ToArray();
            at = new int[lines.Count];
            reach = new decimal[lines.Count + 1, rows.Count];
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                for (int e = 0; e < rows.Count; e++)
                {
                    reach[i, e] = reach[i + 1, e] + (fits[i, e] ? lines[i].Amount : 0);
                }
            }
        }

        // 认出的行写进 into（发票行 id → 摘要）。任何一组没有分法或步数超限：一行也不认。
        public static void Solve(List<RedoLine> lines, List<string> accounts, List<RedoRow> rows, Dictionary<int, string> into)
        {
            Solve(lines, accounts, rows, into, false);
        }

        public static void Solve(List<RedoLine> lines, List<string> accounts, List<RedoRow> rows, Dictionary<int, string> into, bool debitSide)
        {
            if (lines.Count == 0 || lines.Count > SolveMax || rows.Count == 0 || lines.Exists(delegate(RedoLine l) { return l.Amount <= 0; }))
            {
                return;
            }
            Dictionary<int, string> got = new Dictionary<int, string>();
            int[] steps = new int[1];
            foreach (int[][] group in Groups(lines, accounts, rows))
            {
                if (!SolveGroup(group, lines, accounts, rows, new GroupCtx(steps, got, debitSide)))
                {
                    return;
                }
            }
            foreach (KeyValuePair<int, string> pair in got)
            {
                into[pair.Key] = pair.Value;
            }
        }

        sealed class GroupCtx
        {
            public readonly int[] Steps;
            public readonly Dictionary<int, string> Got;
            public readonly bool DebitSide;

            public GroupCtx(int[] steps, Dictionary<int, string> got, bool debitSide)
            {
                Steps = steps;
                Got = got;
                DebitSide = debitSide;
            }
        }

        // 一组：行按金额从大到小（同金额保持表体顺序）搜；没有分法或超限返回 false。
        static bool SolveGroup(int[][] group, List<RedoLine> lines, List<string> accounts, List<RedoRow> rows, GroupCtx ctx)
        {
            List<int> order = new List<int>(group[0]);
            order.Sort(delegate(int a, int b)
            {
                int amount = lines[b].Amount.CompareTo(lines[a].Amount);
                return amount != 0 ? amount : a.CompareTo(b);
            });
            List<RedoRow> sub = new List<RedoRow>();
            foreach (int e in group[1])
            {
                sub.Add(rows[e]);
            }
            ArapVoucherRedoDigestSolve search = new ArapVoucherRedoDigestSolve(order.ConvertAll<RedoLine>(delegate(int i) { return lines[i]; }),
                order.ConvertAll<string>(delegate(int i) { return accounts[i]; }), sub, ctx.Steps, ctx.DebitSide);
            search.Place(0);
            if (search.over || search.found == 0)
            {
                return false;
            }
            foreach (KeyValuePair<int, string> pair in search.seen)
            {
                if (pair.Value != null)
                {
                    ctx.Got[pair.Key] = pair.Value;
                }
            }
            return true;
        }

        // 按「能落」把行和分录连成互不相干的组：[行下标[], 分录下标[]]。没有行能落的分录、哪条分录都落不了的行各自成组（必然无解）。
        static List<int[][]> Groups(List<RedoLine> lines, List<string> accounts, List<RedoRow> rows)
        {
            int n = lines.Count;
            int[] root = new int[n + rows.Count];
            for (int k = 0; k < root.Length; k++)
            {
                root[k] = k;
            }
            for (int i = 0; i < n; i++)
            {
                for (int e = 0; e < rows.Count; e++)
                {
                    if (Fits(lines[i], accounts[i], rows[e]))
                    {
                        root[Find(root, i)] = Find(root, n + e);
                    }
                }
            }
            Dictionary<int, List<int>[]> by = new Dictionary<int, List<int>[]>();
            List<int> keys = new List<int>();
            for (int k = 0; k < root.Length; k++)
            {
                int r = Find(root, k);
                if (!by.ContainsKey(r))
                {
                    by[r] = new List<int>[] { new List<int>(), new List<int>() };
                    keys.Add(r);
                }
                by[r][k < n ? 0 : 1].Add(k < n ? k : k - n);
            }
            return keys.ConvertAll<int[][]>(delegate(int r) { return new int[][] { by[r][0].ToArray(), by[r][1].ToArray() }; });
        }

        static int Find(int[] root, int k)
        {
            while (root[k] != k)
            {
                root[k] = root[root[k]];
                k = root[k];
            }
            return k;
        }

        static bool Fits(RedoLine line, string account, RedoRow row)
        {
            if (account != null && !Same(account, row.Account))
            {
                return false;
            }
            return row.Item.Length == 0 || Same(row.Item, line.Inv);
        }

        // 每行之前最近一行可互换的行的下标（存货、金额、可落的分录都相同），没有为 -1。
        static int[] Peers(List<RedoLine> lines, int count, bool[,] fits)
        {
            int[] peer = new int[lines.Count];
            for (int i = 0; i < lines.Count; i++)
            {
                peer[i] = -1;
                for (int j = i - 1; j >= 0 && peer[i] < 0; j--)
                {
                    if (lines[j].Amount == lines[i].Amount && Same(lines[j].Inv, lines[i].Inv) && SameFits(fits, i, j, count))
                    {
                        peer[i] = j;
                    }
                }
            }
            return peer;
        }

        static bool SameFits(bool[,] fits, int i, int j, int count)
        {
            for (int e = 0; e < count; e++)
            {
                if (fits[i, e] != fits[j, e])
                {
                    return false;
                }
            }
            return true;
        }

        void Place(int i)
        {
            if (over || !Reachable(i))
            {
                return;
            }
            if (i == lines.Count)
            {
                Record();
                return;
            }
            int from = peer[i] >= 0 ? at[peer[i]] : 0;
            for (int e = from; e < rows.Count && !over; e++)
            {
                if (!fits[i, e] || left[e] < lines[i].Amount)
                {
                    continue;
                }
                if (++steps[0] > Budget)
                {
                    over = true;
                    return;
                }
                left[e] -= lines[i].Amount;
                at[i] = e;
                Place(i + 1);
                left[e] += lines[i].Amount;
            }
        }

        // 每条分录剩下没分满的金额，第 i 行及之后能落在它上面的行还凑得够。
        bool Reachable(int i)
        {
            for (int e = 0; e < rows.Count; e++)
            {
                if (left[e] > reach[i, e])
                {
                    return false;
                }
            }
            return true;
        }

        // 一种分法：每条分录都正好分满才算。可互换的一组落在摘要不同的分录上时，这组各行在这种分法里记为不一致。
        void Record()
        {
            foreach (decimal rest in left)
            {
                if (rest != 0)
                {
                    return;
                }
            }
            found++;
            for (int i = 0; i < lines.Count; i++)
            {
                string digest = GroupAgrees(i) ? rows[at[i]].Digest : null;
                Note(lines[i].Id, digest);
            }
        }

        // 第 i 行与它可互换的各行（沿 peer 链）落在的分录摘要都相同。
        bool GroupAgrees(int i)
        {
            string digest = rows[at[i]].Digest;
            for (int j = 0; j < lines.Count; j++)
            {
                if (j != i && Linked(i, j) && rows[at[j]].Digest != digest)
                {
                    return false;
                }
            }
            return true;
        }

        bool Linked(int i, int j)
        {
            int low = Math.Min(i, j);
            int high = Math.Max(i, j);
            for (int k = high; k >= 0; k = peer[k])
            {
                if (k == low)
                {
                    return true;
                }
            }
            return false;
        }

        void Note(int id, string digest)
        {
            string before;
            if (!seen.TryGetValue(id, out before))
            {
                seen[id] = digest;
                return;
            }
            if (before != digest)
            {
                seen[id] = null;
            }
        }

        static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
