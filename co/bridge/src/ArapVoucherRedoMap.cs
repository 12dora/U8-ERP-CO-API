using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 往来明细行对凭证分录的唯一规则（导入前能否补回、补回回写、逐行核对同用），照制单合并的样子（ArapVoucherPlan.Merge）反推：
    // 明细行按制单拼分录的取法（ArapVoucherBuild.DetailLine，金额为 0 的不出分录）得出科目、借贷列、往来单位、部门、个人、项目，
    // 属于本单据里这几项相符的分录（分录上没带的辅助项不比；项目按科目核算的那一项比，ArapVoucherLines.ItemOf）；
    // 几行归同一条即合并。仍有几条分录分不开（没有合并）时按顺序一行一条。最后逐条分录核对：归到它的明细行金额合计（带符号）
    // 等于分录金额，否则这几行都不认。现金 / 银行结算的单据在此之前已拒绝（ArapVoucherRedoCheck.NotCash）。
    internal static partial class ArapVoucherRedoNorm
    {
        // 分不开的几条分录（下标）和落在它们上面的明细行（下标）。
        sealed class Tie
        {
            public List<int> Fit;
            public readonly List<int> Parts = new List<int>();
        }

        // 往来明细 Auto_ID → 分录号、票据登记行（iFlag=3）用的（单据、科目）第一行分录号。
        // rows 按分录号排，shell.Bills 给出各行的单据。
        internal static void Entries(VoucherPlan shell, List<RedoRow> rows)
        {
            for (int bill = 0; bill < shell.Docs.Count; bill++)
            {
                MapBill(shell, rows, bill);
            }
        }

        static void MapBill(VoucherPlan shell, List<RedoRow> rows, int bill)
        {
            List<RedoRow> own = new List<RedoRow>();
            List<int> numbers = new List<int>();
            for (int i = 0; i < shell.Bills.Count && i < rows.Count; i++)
            {
                if (shell.Bills[i] == bill)
                {
                    own.Add(rows[i]);
                    numbers.Add(i + 1);
                }
            }
            VoucherDoc doc = shell.Docs[bill];
            List<VoucherPart> parts = DetailParts(doc);
            int[] at = Match(own, parts, doc.Flag == "AP");
            for (int i = 0; i < parts.Count; i++)
            {
                if (at[i] >= 0)
                {
                    Remember(shell, bill, parts[i], numbers[at[i]]);
                }
            }
        }

        // 同制单 ArapVoucherPlan.Remember：按明细行记分录号，另记该单据该科目回写明细的第一行分录。
        static void Remember(VoucherPlan shell, int bill, VoucherPart part, int entry)
        {
            shell.Entries[part.Aid] = entry;
            string key = VoucherPlan.AccountKey(bill, part.Account);
            int first;
            if (!shell.ByAccount.TryGetValue(key, out first) || entry < first)
            {
                shell.ByAccount[key] = entry;
            }
        }

        // 单据的往来明细拼出的分录行（合并之前）：金额为 0 的行、票据登记行不在内。
        static List<VoucherPart> DetailParts(VoucherDoc doc)
        {
            return doc.Rows.ConvertAll<VoucherPart>(delegate(Dictionary<string, object> row) { return ArapVoucherBuild.DetailLine(doc, row); })
                .FindAll(delegate(VoucherPart part) { return part != null && part.Amount != 0; });
        }

        // 各明细行对应 own 里的第几条分录（下标），认不出为 -1。
        static int[] Match(List<RedoRow> own, List<VoucherPart> parts, bool ap)
        {
            int[] at = new int[parts.Count];
            Dictionary<string, Tie> ties = new Dictionary<string, Tie>(StringComparer.Ordinal);
            for (int i = 0; i < parts.Count; i++)
            {
                at[i] = -1;
                List<int> fit = Candidates(own, parts[i], ap);
                if (fit.Count == 1)
                {
                    at[i] = fit[0];
                }
                else if (fit.Count > 1)
                {
                    Collect(ties, fit, i);
                }
            }
            foreach (Tie tie in ties.Values)
            {
                for (int k = 0; k < tie.Fit.Count && k < tie.Parts.Count; k++)
                {
                    at[tie.Parts[k]] = tie.Fit[k];
                }
            }
            DropUneven(own, parts, at);
            return at;
        }

        static List<int> Candidates(List<RedoRow> own, VoucherPart part, bool ap)
        {
            List<int> fit = new List<int>();
            for (int e = 0; e < own.Count; e++)
            {
                if (Fits(own[e], part, ap))
                {
                    fit.Add(e);
                }
            }
            return fit;
        }

        static void Collect(Dictionary<string, Tie> ties, List<int> fit, int part)
        {
            string key = string.Join(",", fit.ConvertAll<string>(Int).ToArray());
            Tie tie;
            if (!ties.TryGetValue(key, out tie))
            {
                tie = new Tie();
                tie.Fit = fit;
                ties[key] = tie;
            }
            tie.Parts.Add(part);
        }

        // 归到一条分录的明细行金额合计（带符号）不等于分录金额：这几行都不认。
        static void DropUneven(List<RedoRow> own, List<VoucherPart> parts, int[] at)
        {
            decimal[] sums = new decimal[own.Count];
            for (int i = 0; i < parts.Count; i++)
            {
                if (at[i] >= 0)
                {
                    sums[at[i]] += parts[i].Amount;
                }
            }
            for (int i = 0; i < parts.Count; i++)
            {
                if (at[i] >= 0 && sums[at[i]] != Amount(own[at[i]], parts[i]))
                {
                    at[i] = -1;
                }
            }
        }

        // 分录在该明细行那一借贷列上的金额。
        static decimal Amount(RedoRow entry, VoucherPart part)
        {
            return part.Debit ? entry.Debit : entry.Credit;
        }

        static bool Fits(RedoRow entry, VoucherPart part, bool ap)
        {
            return Same(entry.Account, part.Account) && Amount(entry, part) != 0 && SameAux(entry, part.Ctx, ap);
        }

        static bool SameAux(RedoRow entry, VoucherCtx ctx, bool ap)
        {
            return Carried(ap ? entry.Supplier : entry.Customer, ctx.Dw) && Carried(entry.Dept, ctx.Dept)
                && Carried(entry.Person, ctx.Person)
                && (entry.Item.Length == 0 || Same(entry.Item, ArapVoucherLines.ItemOf(entry.ItemClass, entry.ItemByStock, ctx)));
        }

        // 分录没带该项（科目不核算）或明细行取不到（部门按个人档案带出）时不比。
        static bool Carried(string onEntry, string onLine)
        {
            return onEntry.Length == 0 || onLine.Length == 0 || Same(onEntry, onLine);
        }

        // 分录与往来明细能不能一一说清（导入前的 Reproduces、补回的 Apply 同用）：先核对往来分录（Receivables），再认明细行对应的分录
        // （记进 shell），每条往来分录都要有明细行、没有分录的明细行都有去处。能说清返回 null，此后补回的核对不会因为对应关系失败。
        internal static string Paired(VoucherPlan shell, List<RedoRow> rows)
        {
            string wrong = Receivables(rows, shell.Bills, shell.Docs);
            if (wrong != null)
            {
                return wrong;
            }
            Entries(shell, rows);
            HashSet<int> used = new HashSet<int>(shell.Entries.Values);
            for (int bill = 0; bill < shell.Docs.Count; bill++)
            {
                RedoRow lost = OwnReceivables(rows, shell.Bills, bill, shell.Docs[bill]).Find(
                    delegate(RedoRow row) { return !used.Contains(row.Entry); });
                string problem = lost != null ? "第 " + Int(lost.Entry) + " 行往来分录的金额与往来明细对不上" : Unentered(shell, bill);
                if (problem != null)
                {
                    return "单据 " + shell.Docs[bill].Code + "：" + problem;
                }
            }
            return null;
        }

        // 没有分录的明细行只能是零额、合并后抵消为 0 的行（按科目合计为 0）。不符返回原因。
        static string Unentered(VoucherPlan shell, int bill)
        {
            VoucherDoc doc = shell.Docs[bill];
            Dictionary<string, decimal> net = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> row in doc.Rows)
            {
                string account = CoRows.Col(row, "cCode");
                if (shell.EntryOf(bill, row) > 0)
                {
                    continue;
                }
                decimal had;
                net.TryGetValue(account, out had);
                net[account] = had + WriteoffSql.Num(CoRows.Col(row, "dm")) - WriteoffSql.Num(CoRows.Col(row, "cm"));
            }
            foreach (KeyValuePair<string, decimal> pair in net)
            {
                if (pair.Value != 0)
                {
                    return "科目 " + pair.Key + " 的往来明细没有对应的分录";
                }
            }
            return null;
        }
    }
}
