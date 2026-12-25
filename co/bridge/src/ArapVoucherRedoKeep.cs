using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 发票的一行收入：有本币无税金额的销售发票表体行（同制单只给这些行出收入分录，ArapVoucherBuild.InvoiceLine）。
    internal sealed class RedoLine
    {
        public int Bill;
        public int Id;
        public string Inv = "";
        public string InvName = "";
        public decimal Amount;
        // 表体数量（六位小数）：金额相同、数量也相同的同存货行可以互换（Solve 的 classes）。
        public decimal Qty;
    }

    // 凭证重做「只改调用方给的，其余沿用凭证现在的」：
    // - 收入科目：没给的每一行（凭证里每张发票的每一行）沿用现在的科目（Current），按前像认：该发票的收入行（贷方、非受控、
    //   不是销项税科目，来源单据号是该发票，单张凭证的空来源单据号也算）里项目 = 该行存货的那些行；只有一个科目、且合计正好是
    //   该存货发票行的合计就是它，否则按金额把各发票行分到这些分录上（Solve，要正好分满），每种分法都落在同一科目才算认出
    //   （金额、数量都相同的行组内按表体顺序对分录顺序配；这组落在几个科目上时配对不一定是凭证上的那一行，记进 Pooled：
    //   不在 current_accounts、改了其中一行其余各行进 reset_lines，见 ArapVoucherRedoSolve.cs）。存货对不上（科目不核算存货等）时，
    //   该发票没对上存货的收入行只有一个科目、且合计不少于这些发票行的合计，或者全部收入行只有一个科目，就是它；否则同样按金额
    //   把这些发票行分到没对上存货的收入行上（ArapVoucherRedoSolve.cs 的 Fill：要正好分满，可互换的行同上）。
    //   都认不出：按 U8 科目设置取，行号列进 reset_lines（不会悄悄换成别的科目）。
    // - 摘要：没给时每张发票沿用它现在的往来行摘要（Digests），没有就用该发票任一行的、再没有用整张第一行往来分录的，都没有按单据取。
    internal static partial class ArapVoucherRedoKeep
    {
        // 每张发票的收入行（RedoLine）和凭证里可能出现的销项税科目（按发票各行的对方科目设置 / 基本科目设置，同制单）。
        public static List<RedoLine> Lines(object conn, List<VoucherDoc> docs, int year, HashSet<string> taxes)
        {
            List<RedoLine> lines = new List<RedoLine>();
            if (docs.Count == 0 || ArapVoucherDoc.IsReceipt(docs[0].DocKind))
            {
                return lines;
            }
            for (int bill = 0; bill < docs.Count; bill++)
            {
                VoucherDoc doc = docs[bill];
                if (doc.DocKind == "ar_bill" || doc.DocKind == "ap_bill")
                {
                    AddBillLines(conn, doc, bill, year, taxes, lines);
                }
                else
                {
                    AddInvoiceLines(conn, doc, bill, year, taxes, lines);
                }
            }
            return lines;
        }

        static void AddInvoiceLines(object conn, VoucherDoc doc, int bill, int year, HashSet<string> taxes, List<RedoLine> lines)
        {
            bool sale = doc.DocKind == "sale_invoice";
            OppKeys partner = ArapVoucherBuild.Partner(conn, doc, sale ? ArapVoucherBuild.SaleBizSql : ArapVoucherBuild.BuyBizSql);
            string taxCol = sale ? ArapVoucherAcct.SaleTax : ArapVoucherAcct.BuyTax;
            foreach (Dictionary<string, object> row in LineCap.QueryLines(conn, ArapVoucherBuild.BodySql(sale), new object[] { doc.Id }))
            {
                if (WriteoffSql.Num(CoRows.Col(row, "m")) != 0)
                {
                    lines.Add(Line(bill, row));
                }
                if (WriteoffSql.Num(CoRows.Col(row, "t")) != 0)
                {
                    OppKeys keys = ArapVoucherAcct.Line(partner, CoRows.Col(row, "cInvCode"), CoRows.Col(row, "invc"),
                        WriteoffSql.Num(CoRows.Col(row, "r")));
                    string tax = ArapVoucherAcct.Find(conn, doc.Flag, year, taxCol, keys);
                    if (tax != null)
                    {
                        taxes.Add(tax);
                    }
                }
            }
        }

        static void AddBillLines(object conn, VoucherDoc doc, int bill, int year, HashSet<string> taxes, List<RedoLine> lines)
        {
            OppKeys partner = ArapVoucherBuild.Partner(conn, doc, null);
            string taxCol = doc.Flag == "AP" ? ArapVoucherAcct.BuyTax : ArapVoucherAcct.SaleTax;
            foreach (Dictionary<string, object> row in LineCap.QueryLines(conn, ArapVoucherBuild.BillBodySql(), new object[] { doc.Id }))
            {
                decimal taxed = WriteoffSql.Num(CoRows.Col(row, "t"));
                string net = CoRows.Col(row, "n");
                decimal amt = taxed == 0 ? WriteoffSql.Num(CoRows.Col(row, "a"))
                    : (net.Length > 0 ? WriteoffSql.Num(net) : WriteoffSql.Num(CoRows.Col(row, "a")) - taxed);
                if (amt != 0)
                {
                    RedoLine one = new RedoLine();
                    one.Bill = bill;
                    one.Id = CoRows.AsId(CoRows.Col(row, "aid"));
                    one.Amount = amt;
                    lines.Add(one);
                }
                if (taxed != 0)
                {
                    OppKeys keys = ArapVoucherAcct.Line(partner, "", "", WriteoffSql.Num(CoRows.Col(row, "r")));
                    string tax = ArapVoucherAcct.Find(conn, doc.Flag, year, taxCol, keys);
                    if (tax != null)
                    {
                        taxes.Add(tax);
                    }
                }
            }
        }

        static RedoLine Line(int bill, Dictionary<string, object> row)
        {
            RedoLine line = new RedoLine();
            line.Bill = bill;
            line.Id = CoRows.AsId(CoRows.Col(row, "aid"));
            line.Inv = CoRows.Col(row, "cInvCode");
            line.InvName = CoRows.Col(row, "iname");
            line.Amount = WriteoffSql.Num(CoRows.Col(row, "m"));
            line.Qty = WriteoffSql.Num(CoRows.Col(row, "q"));
            return line;
        }

        // 认得出的发票行 → 现在的科目（全部发票；含按表体顺序配对的可互换行，见 Find）。
        public static Dictionary<int, string> Current(List<RedoRow> before, List<VoucherDoc> docs, List<RedoLine> lines, HashSet<string> taxes)
        {
            return Find(before, docs, lines, taxes).Map;
        }

        // 认得出的现在的科目和落在几个科目上的可互换行（RedoCurrent）。
        public static RedoCurrent Find(List<RedoRow> before, List<VoucherDoc> docs, List<RedoLine> lines, HashSet<string> taxes)
        {
            RedoCurrent found = new RedoCurrent();
            bool debitSide = docs.Count > 0 && docs[0].Flag == "AP";
            for (int bill = 0; bill < docs.Count; bill++)
            {
                if (Untyped(before, docs, bill))
                {
                    continue;
                }
                List<RedoRow> rows = before.FindAll(delegate(RedoRow r) { return Revenue(r, taxes, debitSide) && Belongs(r, docs, bill); });
                List<RedoLine> own = lines.FindAll(delegate(RedoLine l) { return l.Bill == bill; });
                BillCurrent(rows, own, found, debitSide);
            }
            return found;
        }

        // 收入 / 采购行：应收侧在贷方、应付侧在借方，非受控科目、不是税金科目。
        static bool Revenue(RedoRow row, HashSet<string> taxes)
        {
            return Revenue(row, taxes, false);
        }

        static bool Revenue(RedoRow row, HashSet<string> taxes, bool debitSide)
        {
            return RevenueSide(row, taxes, debitSide) && (debitSide ? row.Debit : row.Credit) > 0;
        }

        // 同上，金额正负都算（红字单据的收入分录是负数）。
        static bool RevenueSide(RedoRow row, HashSet<string> taxes, bool debitSide)
        {
            decimal amount = debitSide ? row.Debit : row.Credit;
            decimal across = debitSide ? row.Credit : row.Debit;
            return row.Other.Length == 0 && across == 0 && amount != 0 && !taxes.Contains(row.Account);
        }

        // 该行分录属于第 bill 张发票：来源单据号是它（U8 客户端改过的是「单号 分录号」），行上有来源单据类型时类型也相同
        // （不同类型的单据可以同号；行上没有类型而单号不唯一时不认）；单张凭证没有来源单据号的行也算。
        internal static bool Belongs(RedoRow row, List<VoucherDoc> docs, int bill)
        {
            string code = docs[bill].Code;
            if (row.BillCode.Length == 0)
            {
                return docs.Count == 1;
            }
            if (row.BillType.Length > 0 ? !Same(row.BillType, docs[bill].VType) : !Unique(docs, code))
            {
                return false;
            }
            return Numbered(row, code);
        }

        static bool Numbered(RedoRow row, string code)
        {
            return row.BillCode == code || row.BillCode.StartsWith(code + " ", StringComparison.Ordinal);
        }

        static bool Unique(List<VoucherDoc> docs, string code)
        {
            return docs.FindAll(delegate(VoucherDoc d) { return d.Code == code; }).Count < 2;
        }

        // 有同号单据、且该单号的分录里有的没有来源单据类型：分不清属于哪一张，整张发票的科目都不认（各行进 reset_lines）。
        static bool Untyped(List<RedoRow> before, List<VoucherDoc> docs, int bill)
        {
            string code = docs[bill].Code;
            return !Unique(docs, code) && before.Exists(delegate(RedoRow r) { return r.BillType.Length == 0 && Numbered(r, code); });
        }

        static void BillCurrent(List<RedoRow> rows, List<RedoLine> own, RedoCurrent found, bool debitSide)
        {
            List<RedoLine> loose = new List<RedoLine>();
            HashSet<string> items = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RedoLine line in own)
            {
                items.Add(line.Inv);
            }
            foreach (string item in items)
            {
                List<RedoLine> group = own.FindAll(delegate(RedoLine l) { return Same(l.Inv, item); });
                List<RedoRow> hit = item.Length == 0 ? new List<RedoRow>() : rows.FindAll(delegate(RedoRow r) { return Same(r.Item, item); });
                if (hit.Count == 0)
                {
                    loose.AddRange(group);
                    continue;
                }
                ByAmounts(group, hit, found, debitSide);
            }
            Loose(rows, items, loose, found, debitSide);
        }

        // 存货对不上的发票行：该发票没对上存货的收入行只有一个科目、且这些行的合计不少于这些发票行的金额合计，
        // 或者全部收入行只有一个科目，就是它；否则按金额分到没对上存货的收入行上（Fill）。
        static void Loose(List<RedoRow> rows, HashSet<string> items, List<RedoLine> loose, RedoCurrent found, bool debitSide)
        {
            if (loose.Count == 0)
            {
                return;
            }
            List<RedoRow> rest = rows.FindAll(delegate(RedoRow r) { return r.Item.Length == 0 || !items.Contains(r.Item); });
            string account = (Amounts(loose) <= Credits(rest, debitSide) ? OneAccount(rest) : null) ?? OneAccount(rows);
            if (account == null)
            {
                Fill(loose, rest, found, debitSide);
                return;
            }
            foreach (RedoLine line in loose)
            {
                found.Map[line.Id] = account;
            }
        }

        // 同一存货的发票行按金额对上项目是该存货的收入行。
        static void ByAmounts(List<RedoLine> group, List<RedoRow> hit, RedoCurrent found, bool debitSide)
        {
            string one = Amounts(group) == Credits(hit, debitSide) ? OneAccount(hit) : null;
            if (one != null)
            {
                foreach (RedoLine line in group)
                {
                    found.Map[line.Id] = one;
                }
                return;
            }
            Assign(group, hit, found, debitSide);
        }

        static decimal Amounts(List<RedoLine> lines)
        {
            decimal sum = 0;
            foreach (RedoLine line in lines)
            {
                sum += line.Amount;
            }
            return sum;
        }

        static decimal Credits(List<RedoRow> rows, bool debitSide)
        {
            decimal sum = 0;
            foreach (RedoRow row in rows)
            {
                sum += debitSide ? row.Debit : row.Credit;
            }
            return sum;
        }

        // 行里只有一个科目时返回它；没有行或几个科目返回 null。
        static string OneAccount(List<RedoRow> rows)
        {
            string account = null;
            foreach (RedoRow row in rows)
            {
                if (account != null && !Same(account, row.Account))
                {
                    return null;
                }
                account = row.Account;
            }
            return account;
        }

        // 没给摘要时每张发票沿用的摘要（按 docs 顺序，空串表示按单据取）。
        public static List<string> Digests(List<RedoRow> before, List<VoucherDoc> docs)
        {
            string first = "";
            foreach (RedoRow row in before)
            {
                if (row.Other.Length > 0 && row.Digest.Length > 0)
                {
                    first = row.Digest;
                    break;
                }
            }
            List<string> list = new List<string>();
            for (int bill = 0; bill < docs.Count; bill++)
            {
                list.Add(DigestOf(before, docs, bill, true) ?? DigestOf(before, docs, bill, false) ?? first);
            }
            return list;
        }

        static string DigestOf(List<RedoRow> before, List<VoucherDoc> docs, int bill, bool controlled)
        {
            foreach (RedoRow row in before)
            {
                if ((!controlled || row.Other.Length > 0) && row.Digest.Length > 0 && Belongs(row, docs, bill))
                {
                    return row.Digest;
                }
            }
            return null;
        }

        // 拼分录用的收入科目：调用方给的，加上没给、认得出的行沿用现在的；没给也认不出的行号放进 reset（按 U8 科目设置取）。
        // 落在几个科目上的可互换行（pooled）一行都没给时按表体顺序配对沿用（凭证不变）；给了其中一行，其余各行也放进 reset
        // （按表体顺序的配对不一定是凭证上的那一行，沿用会把收入悄悄挪到别的科目）。
        public static Dictionary<int, string> Overrides(Dictionary<int, string> given, Dictionary<int, string> current,
            List<int[]> pooled, List<RedoLine> lines, List<int> reset)
        {
            Dictionary<int, string> merged = new Dictionary<int, string>(given);
            HashSet<int> broken = Broken(given, pooled);
            foreach (RedoLine line in lines)
            {
                string account;
                if (given.ContainsKey(line.Id))
                {
                    continue;
                }
                if (!broken.Contains(line.Id) && current.TryGetValue(line.Id, out account))
                {
                    merged[line.Id] = account;
                }
                else
                {
                    reset.Add(line.Id);
                }
            }
            return merged;
        }

        static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // 响应的 bills：[{type, id, code, vouch_type, digest, lines:[{id, inv_code, inv_name, amount}]}]；digests 按单据顺序。
        public static List<object> BillsView(List<VoucherDoc> docs, List<RedoLine> lines, List<string> digests)
        {
            List<object> bills = new List<object>();
            for (int bill = 0; bill < docs.Count; bill++)
            {
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["type"] = docs[bill].DocKind;
                one["id"] = docs[bill].Id;
                one["code"] = docs[bill].Code;
                one["vouch_type"] = docs[bill].VType;
                one["digest"] = bill < digests.Count ? digests[bill] : null;
                List<object> rows = new List<object>();
                foreach (RedoLine line in lines)
                {
                    if (line.Bill == bill)
                    {
                        rows.Add(LineView(line));
                    }
                }
                one["lines"] = rows;
                bills.Add(one);
            }
            return bills;
        }

        static Dictionary<string, object> LineView(RedoLine line)
        {
            Dictionary<string, object> one = new Dictionary<string, object>();
            one["id"] = line.Id;
            one["inv_code"] = line.Inv;
            one["inv_name"] = line.InvName.Length > 0 ? line.InvName : null;
            one["amount"] = line.Amount;
            return one;
        }

        // 响应的 current_accounts：{"<发票行 id>": 科目}（JSON 对象的键是字符串）。落在几个科目上的可互换行不在这里
        // （哪行是哪个科目分不出），见 PooledView。
        public static Dictionary<string, object> CurrentView(Dictionary<int, string> current, List<int[]> pooled)
        {
            HashSet<int> skip = new HashSet<int>();
            foreach (int[] ids in pooled)
            {
                skip.UnionWith(ids);
            }
            Dictionary<string, object> view = new Dictionary<string, object>();
            foreach (KeyValuePair<int, string> pair in current)
            {
                if (!skip.Contains(pair.Key))
                {
                    view[pair.Key.ToString(CultureInfo.InvariantCulture)] = pair.Value;
                }
            }
            return view;
        }
    }
}
