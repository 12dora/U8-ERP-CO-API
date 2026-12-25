using System.Collections.Generic;

namespace U8Co
{
    // 凭证重做的按行摘要：给了的行用给的（line_digests），没给的行沿用凭证现在的按行摘要（认得出时；不论给没给 line_digests，
    // 重做都不把已有的按行摘要收拢成整张摘要），其余按制单的规则
    // （ArapVoucherLineDigest.Of：只来自一行发票表体的分录用该行的，汇总几行的分录这些行都给了且相同才用，否则整张摘要）。
    // 步骤：CurrentDigests 认每行发票现在的摘要（ArapVoucherRedoDigestSolve：按金额把全部发票行唯一地分到该发票的全部收入分录上）；
    // Wholes 认每张发票现在的整张摘要；LineDigests 合成拼分录用的按行摘要；没给 digest 时 KeepRowDigests 让往来、销项税分录保留现在的摘要。
    internal static partial class ArapVoucherRedoKeep
    {
        // 每行发票现在的收入分录摘要（认得出的才有）：逐张发票交给 ArapVoucherRedoDigestSolve。
        public static Dictionary<int, string> CurrentDigests(RedoWork work)
        {
            Dictionary<int, string> found = new Dictionary<int, string>();
            HashSet<int> pooled = PooledIds(work);
            bool debitSide = work.Docs.Count > 0 && work.Docs[0].Flag == "AP";
            List<RedoRow> ruled = work.Ruled;
            for (int bill = 0; bill < work.Docs.Count; bill++)
            {
                int at = bill;
                List<RedoRow> rows = ruled.FindAll(delegate(RedoRow r) { return Revenue(r, work.Taxes, debitSide) && Belongs(r, work.Docs, at); });
                List<RedoLine> own = work.Lines.FindAll(delegate(RedoLine l) { return l.Bill == at; });
                List<string> accounts = own.ConvertAll<string>(delegate(RedoLine l) { return AccountOf(work, pooled, l.Id); });
                ArapVoucherRedoDigestSolve.Solve(own, accounts, rows, found, debitSide);
            }
            return found;
        }

        static HashSet<int> PooledIds(RedoWork work)
        {
            HashSet<int> pooled = new HashSet<int>();
            foreach (int[] ids in work.Pooled)
            {
                pooled.UnionWith(ids);
            }
            return pooled;
        }

        // 该行现在的收入科目：认得出（current_accounts，不在可互换组里）时是它，否则 null（分配时不限科目）。
        static string AccountOf(RedoWork work, HashSet<int> pooled, int id)
        {
            string account;
            return !pooled.Contains(id) && work.Current.TryGetValue(id, out account) ? account : null;
        }

        // 每张发票现在的整张摘要（按 docs 顺序，空串表示按单据取）。往来行可能按科目拆开、带着按行摘要，不能只看第一条往来分录：
        // 先看销项税分录（都相同时）；再看汇总了几行发票、且不是「所含各行现在的摘要都等于它」的往来分录；再看摘要不是任何一行
        // 发票现在摘要的往来分录；都定不下来时同原来（Digests：第一条往来分录的摘要，没有再取该发票任一行的）。
        // 同时记 work.BillDigests（给调用方看的现在的整张摘要）：定得下来就是它；猜的时各往来分录摘要相同才给，否则 null。
        public static List<string> Wholes(RedoWork work, Dictionary<int, string> recognized)
        {
            List<string> old = Digests(work.Before, work.Docs);
            List<string> list = new List<string>();
            work.WholeGuessed.Clear();
            work.BillDigests.Clear();
            for (int bill = 0; bill < work.Docs.Count; bill++)
            {
                string whole = WholeOf(work, recognized, bill);
                work.WholeGuessed.Add(whole == null);
                list.Add(whole ?? old[bill]);
                work.BillDigests.Add(whole ?? Common(ControlledRows(work, bill)));
            }
            return list;
        }

        // 第 bill 张单据的往来分录。
        static List<RedoRow> ControlledRows(RedoWork work, int bill)
        {
            return work.Ruled.FindAll(delegate(RedoRow r) { return r.Other.Length > 0 && Belongs(r, work.Docs, bill); });
        }

        static string WholeOf(RedoWork work, Dictionary<int, string> recognized, int bill)
        {
            VoucherDoc doc = work.Docs[bill];
            bool debitSide = doc.Flag == "AP";
            List<RedoRow> own = work.Ruled.FindAll(delegate(RedoRow r) { return Belongs(r, work.Docs, bill); });
            string tax = Common(own.FindAll(delegate(RedoRow r)
            {
                bool side = debitSide ? r.Debit > 0 : r.Credit > 0;
                return r.Other.Length == 0 && side && work.Taxes.Contains(r.Account);
            }));
            if (tax != null)
            {
                return tax;
            }
            List<RedoRow> dw = ControlledRows(work, bill);
            string wide = Common(dw.FindAll(delegate(RedoRow r) { return Wide(doc, recognized, r); }));
            if (wide != null)
            {
                return wide;
            }
            HashSet<string> lineDigests = new HashSet<string>();
            foreach (RedoLine line in work.Lines)
            {
                string digest;
                if (line.Bill == bill && recognized.TryGetValue(line.Id, out digest))
                {
                    lineDigests.Add(digest);
                }
            }
            return Common(dw.FindAll(delegate(RedoRow r) { return !lineDigests.Contains(r.Digest); }));
        }

        // 往来分录汇总了几行发票（往来明细 ino_id 指向它、iBVid 不同），且不是所含各行现在的摘要都等于它（那样分不出是整张还是按行）。
        static bool Wide(VoucherDoc doc, Dictionary<int, string> recognized, RedoRow row)
        {
            HashSet<string> lines = new HashSet<string>();
            foreach (Dictionary<string, object> detail in doc.Rows)
            {
                if (CoRows.AsId(CoRows.Col(detail, "ino")) == row.Entry && CoRows.AsId(CoRows.Col(detail, "bvid")) > 0)
                {
                    lines.Add(CoRows.Col(detail, "bvid"));
                }
            }
            if (lines.Count < 2)
            {
                return false;
            }
            foreach (string id in lines)
            {
                string digest;
                if (!recognized.TryGetValue(CoRows.AsId(id), out digest) || digest != row.Digest)
                {
                    return true;
                }
            }
            return false;
        }

        // 几行的摘要都相同且不为空时返回它；没有行、摘要不同或为空返回 null。
        static string Common(List<RedoRow> rows)
        {
            string digest = null;
            foreach (RedoRow row in rows)
            {
                if (row.Digest.Length == 0 || (digest != null && digest != row.Digest))
                {
                    return null;
                }
                digest = row.Digest;
            }
            return digest;
        }

        // 拼分录用的按行摘要：调用方给的，加上没给的行沿用认得出的现在的摘要（与该发票整张摘要 wholes 相同的不记：按规则同样得到
        // 整张摘要，调用方改了 digest 时跟着新摘要；但整张摘要是最后猜的、而该发票认出的按行摘要不全相同时全部都记，不拿猜的去比）。没给、认不出、而该发票现在有不等于整张摘要的收入分录的行记进 work.ResetDigests
        // （它的摘要可能被收拢成整张摘要）。从没有按行摘要的凭证（收入分录都等于整张摘要）什么也不记，与原来逐字相同。
        public static Dictionary<int, string> LineDigests(Dictionary<int, string> given, RedoWork work, Dictionary<int, string> recognized,
            List<string> wholes)
        {
            Dictionary<int, string> merged = new Dictionary<int, string>(given);
            work.ResetDigests.Clear();
            List<bool> pinAll = PinAll(work, recognized);
            foreach (RedoLine line in work.Lines)
            {
                string digest;
                if (given.ContainsKey(line.Id) || line.Bill >= wholes.Count)
                {
                    continue;
                }
                if (recognized.TryGetValue(line.Id, out digest))
                {
                    if (digest != wholes[line.Bill] || pinAll[line.Bill])
                    {
                        merged[line.Id] = digest;
                    }
                    continue;
                }
                if (HasLineDigest(work, line.Bill, wholes[line.Bill]))
                {
                    work.ResetDigests.Add(line.Id);
                }
            }
            return merged;
        }

        // 各发票：整张摘要是猜的，且认出的按行摘要不全相同。没有按行摘要的凭证（都相同）不受影响。
        static List<bool> PinAll(RedoWork work, Dictionary<int, string> recognized)
        {
            List<bool> list = new List<bool>();
            for (int bill = 0; bill < work.Docs.Count; bill++)
            {
                HashSet<string> seen = new HashSet<string>();
                foreach (RedoLine line in work.Lines)
                {
                    string digest;
                    if (line.Bill == bill && recognized.TryGetValue(line.Id, out digest))
                    {
                        seen.Add(digest);
                    }
                }
                list.Add(bill < work.WholeGuessed.Count && work.WholeGuessed[bill] && seen.Count > 1);
            }
            return list;
        }

        static bool HasLineDigest(RedoWork work, int bill, string whole)
        {
            bool debitSide = work.Docs.Count > 0 && work.Docs[0].Flag == "AP";
            foreach (RedoRow row in work.Ruled)
            {
                if (RevenueSide(row, work.Taxes, debitSide) && Belongs(row, work.Docs, bill) && row.Digest != whole)
                {
                    return true;
                }
            }
            return false;
        }

        // 没给 digest 时：往来分录保留原来那一行的摘要；税金分录保留同一张单据、同科目、同金额的原分录的摘要；
        // 收入分录（可能改写到税金科目上）的摘要已由 LineDigests 定下，不动。
        public static void KeepRowDigests(RedoWork work, VoucherPlan plan)
        {
            bool debitSide = work.Docs.Count > 0 && work.Docs[0].Flag == "AP";
            List<RedoRow> before = work.Ruled;
            // 与前像同按规则方向比较（列在借贷另一方的对方分录换回）。
            List<RedoRow> after = ArapVoucherOpposite.Ruled(ArapVoucherRedoRows.FromPlan(plan), work.Kind);
            for (int i = 0; i < plan.Draft.Lines.Count; i++)
            {
                if (plan.Income.Exists(delegate(IncomeLine one) { return one.Entry == i + 1; }))
                {
                    continue;
                }
                string kept = plan.Controlled.Contains(i + 1)
                    ? Common(before.FindAll(delegate(RedoRow r) { return r.Entry == i + 1 && r.Other.Length > 0; }))
                    : KeptTax(work, before, after[i], plan.Bills[i], debitSide);
                if (kept != null)
                {
                    plan.Draft.Lines[i].Digest = kept;
                }
            }
        }

        static string KeptTax(RedoWork work, List<RedoRow> before, RedoRow line, int bill, bool debitSide)
        {
            decimal amount = debitSide ? line.Debit : line.Credit;
            if (amount == 0 || !work.Taxes.Contains(line.Account))
            {
                return null;
            }
            return Common(before.FindAll(delegate(RedoRow row)
            {
                return row.Other.Length == 0 && (debitSide ? row.Debit : row.Credit) == amount && Same(row.Account, line.Account)
                    && Belongs(row, work.Docs, bill);
            }));
        }
    }
}
