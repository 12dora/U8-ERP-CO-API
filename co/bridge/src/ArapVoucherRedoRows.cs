using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 凭证重做比较用的一行分录：前像从总账读（Read），后像从拼好的分录来（FromPlan）。
    internal sealed class RedoRow
    {
        public int Entry;
        public string Account = "";
        public string Name = "";
        public string Digest = "";
        public decimal Debit;
        public decimal Credit;
        public decimal Qty;
        public string Customer = "";
        public string Supplier = "";
        public string Item = "";
        // 部门、个人辅助项（认往来明细行用，不进行摘要和响应）。
        public string Dept = "";
        public string Person = "";
        // 科目核算的项目大类、大类档案是否存货（项目取哪一个见 ArapVoucherLines.ItemOf），科目是否现金 / 银行（ArapVoucherLines.Marks）。
        public string ItemClass = "";
        public bool ItemByStock;
        public bool Cash;
        // 凭证行原始单据号 coutid（U8 客户端改过的是「单号 分录号」，插入的行为空）。
        public string BillCode = "";
        // 来源单据类型 coutbillsign（认分录属于哪张单据用，不进行摘要和响应；客户端插入的行、来源列待补回的行为空）。
        public string BillType = "";
        // 只在前像上有：制单系统、外部业务号、科目的受控系统 code.cother、附单据数。
        public string OutSys = "";
        public string OutNo = "";
        public string Other = "";
        public int Docs;

        public RedoRow Copy()
        {
            return (RedoRow)MemberwiseClone();
        }
    }

    // 前像读取、行摘要（rows_hash）、响应里的行、两份分录是否相同（判断「改过」与回读）。
    internal static class ArapVoucherRedoRows
    {
        internal const string RowSql = "select convert(varchar(6), g.inid) as inid, g.ccode, isnull(c.ccode_name,N'') as cname, "
            + "isnull(g.cdigest,N'') as cdigest, convert(varchar(40), convert(decimal(28,2), isnull(g.md,0))) as md, "
            + "convert(varchar(40), convert(decimal(28,2), isnull(g.mc,0))) as mc, "
            + "convert(varchar(40), convert(decimal(28,6), isnull(g.nd_s,0))) as nd_s, "
            + "convert(varchar(40), convert(decimal(28,6), isnull(g.nc_s,0))) as nc_s, isnull(g.ccus_id,N'') as ccus_id, "
            + "isnull(g.csup_id,N'') as csup_id, isnull(g.citem_id,N'') as citem_id, isnull(g.coutid,N'') as coutid, isnull(g.coutsysname,N'') as outsys, "
            + "isnull(g.coutbillsign,N'') as billtype, "
            + "isnull(g.coutno_id,N'') as outno, isnull(c.cother,N'') as cother, convert(varchar(12), isnull(g.idoc,0)) as idoc, "
            + "isnull(g.cdept_id,N'') as cdept_id, isnull(g.cperson_id,N'') as cperson_id, isnull(c.cass_item,N'') as itemcls, "
            + "case when exists (select 1 from fitem f where f.citem_class=c.cass_item and ltrim(rtrim(f.ctable))=N'inventory') "
            + "then '1' else '0' end as bystock, convert(int, isnull(c.bcash,0)) as bcash, convert(int, isnull(c.bbank,0)) as bbank "
            + "from GL_accvouch g left join code c on c.iyear=g.iyear and c.ccode=g.ccode "
            + "where g.iyear=? and g.iperiod=? and g.csign=? and g.ino_id=? order by g.inid";

        public static List<RedoRow> Read(object conn, GlKey key)
        {
            List<RedoRow> rows = new List<RedoRow>();
            foreach (Dictionary<string, object> raw in Rows.Query(conn, RowSql, GlSql.KeyArgs(key), ArapVoucherPlan.MaxEntries + 1))
            {
                rows.Add(Of(raw));
            }
            return rows;
        }

        internal static RedoRow Of(Dictionary<string, object> raw)
        {
            RedoRow row = new RedoRow();
            row.Entry = CoRows.AsId(CoRows.Col(raw, "inid"));
            row.Account = CoRows.Col(raw, "ccode");
            row.Name = CoRows.Col(raw, "cname");
            row.Digest = CoRows.Col(raw, "cdigest");
            row.Debit = WriteoffSql.Num(CoRows.Col(raw, "md"));
            row.Credit = WriteoffSql.Num(CoRows.Col(raw, "mc"));
            decimal nd = WriteoffSql.Num(CoRows.Col(raw, "nd_s"));
            decimal nc = WriteoffSql.Num(CoRows.Col(raw, "nc_s"));
            row.Qty = row.Debit != 0 ? nd : (nc != 0 ? nc : nd);
            row.Customer = CoRows.Col(raw, "ccus_id");
            row.Supplier = CoRows.Col(raw, "csup_id");
            row.Item = CoRows.Col(raw, "citem_id");
            row.Dept = CoRows.Col(raw, "cdept_id");
            row.Person = CoRows.Col(raw, "cperson_id");
            row.ItemClass = CoRows.Col(raw, "itemcls");
            row.ItemByStock = CoRows.Col(raw, "bystock") == "1";
            row.Cash = GlSql.Bit(raw, "bcash") || GlSql.Bit(raw, "bbank");
            row.BillCode = CoRows.Col(raw, "coutid");
            row.BillType = CoRows.Col(raw, "billtype");
            row.OutSys = CoRows.Col(raw, "outsys");
            row.OutNo = CoRows.Col(raw, "outno");
            row.Other = CoRows.Col(raw, "cother").Trim();
            row.Docs = CoRows.AsId(CoRows.Col(raw, "idoc"));
            return row;
        }

        // 拼好的分录（分录号 = 下标 + 1）；来源单据号、类型是该行所属单据的单号和类型（回写后凭证上就是它们）。
        public static List<RedoRow> FromPlan(VoucherPlan plan)
        {
            List<RedoRow> rows = new List<RedoRow>();
            for (int i = 0; i < plan.Draft.Lines.Count; i++)
            {
                RedoRow row = FromLine(plan.Draft.Lines[i]);
                row.Entry = i + 1;
                row.Name = i < plan.Names.Count ? plan.Names[i] ?? "" : "";
                if (i < plan.Bills.Count)
                {
                    row.BillCode = plan.Docs[plan.Bills[i]].Code;
                    row.BillType = plan.Docs[plan.Bills[i]].VType;
                }
                rows.Add(row);
            }
            return rows;
        }

        // 拼好的一行分录上的科目、摘要、金额、数量和辅助项。
        static RedoRow FromLine(GlLine line)
        {
            RedoRow row = new RedoRow();
            row.Account = line.Account ?? "";
            row.Digest = line.Digest ?? "";
            row.Debit = line.Debit;
            row.Credit = line.Credit;
            row.Qty = line.Qty;
            row.Customer = line.Customer ?? "";
            row.Supplier = line.Supplier ?? "";
            row.Item = line.Item ?? "";
            row.Dept = line.Dept ?? "";
            row.Person = line.Person ?? "";
            row.ItemClass = line.ItemClass ?? "";
            row.ItemByStock = line.ItemByStock;
            return row;
        }

        // rows_hash：逐行「分录号、科目、摘要、借、贷、数量、客户、项目、来源单据号」的 SHA-256（小写十六进制）。
        // 金额两位小数，数量按账套数量小数位（digits，iStrsQuanDecDgt，与 Diff 的数量容差同一设置）四舍五入：回读通过 Diff 的分录
        // 与拼好的分录行摘要相同（预演的 after_hash = 重做 / repair 的 rows_hash）。前像、回读同用，调用方拿它做 expect.rows_hash。
        public static string Hash(List<RedoRow> rows, int digits)
        {
            StringBuilder sb = new StringBuilder();
            foreach (RedoRow row in rows)
            {
                string[] parts = row.Supplier.Length > 0
                    ? new string[]
                    {
                        Int(row.Entry), row.Account, row.Digest, Money(row.Debit), Money(row.Credit), QtyText(row.Qty, digits), row.Customer,
                        row.Supplier, row.Item, row.BillCode
                    }
                    : new string[]
                    {
                        Int(row.Entry), row.Account, row.Digest, Money(row.Debit), Money(row.Credit), QtyText(row.Qty, digits), row.Customer,
                        row.Item, row.BillCode
                    };
                sb.Append(string.Join("\u0001", parts)).Append('\n');
            }
            return Crypto.Hex(Crypto.Sha256(Encoding.UTF8.GetBytes(sb.ToString())));
        }

        // 响应里的一行：{inid, account, account_name, digest, debit, credit, qty, customer, item, bill_code}（空值为 null）。
        public static List<object> View(List<RedoRow> rows)
        {
            List<object> list = new List<object>();
            foreach (RedoRow row in rows)
            {
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["inid"] = row.Entry;
                one["account"] = row.Account;
                one["account_name"] = Opt(row.Name);
                one["digest"] = row.Digest;
                one["debit"] = row.Debit;
                one["credit"] = row.Credit;
                one["qty"] = row.Qty;
                one["customer"] = Opt(row.Customer);
                if (row.Supplier.Length > 0)
                {
                    one["supplier"] = row.Supplier;
                }
                one["item"] = Opt(row.Item);
                one["bill_code"] = Opt(row.BillCode);
                list.Add(one);
            }
            return list;
        }

        // 两份分录相同：行数、逐行科目、借贷金额、摘要、客户、项目相同，数量差在 QtyTolerance 内（digits：账套数量小数位）。
        // 不符返回原因（第几行哪一项），相同返回 null。
        public static string Diff(List<RedoRow> have, List<RedoRow> want, int digits)
        {
            if (have.Count != want.Count)
            {
                return "分录 " + Int(have.Count) + " 行，应为 " + Int(want.Count) + " 行";
            }
            for (int i = 0; i < have.Count; i++)
            {
                string what = RowDiff(have[i], want[i], digits);
                if (what != null)
                {
                    return "第 " + Int(i + 1) + " 行分录的" + what + "不同";
                }
            }
            return null;
        }

        static string RowDiff(RedoRow have, RedoRow want, int digits)
        {
            if (have.Entry != want.Entry || !Same(have.Account, want.Account))
            {
                return "科目";
            }
            if (have.Debit != want.Debit || have.Credit != want.Credit)
            {
                return "金额";
            }
            if (have.Digest != want.Digest)
            {
                return "摘要";
            }
            if (!Same(have.Customer, want.Customer) || !Same(have.Supplier, want.Supplier) || !Same(have.Item, want.Item))
            {
                return "辅助核算";
            }
            decimal tol = ArapVoucherBack.QtyTolerance(want.Qty, digits);
            return Math.Abs(have.Qty - want.Qty) <= tol ? null : "数量";
        }

        // U8 客户端改过的痕迹：有行没有来源单据号（客户端插入的行）或来源单据号是「单号 分录号」，
        // 或来源列不是本凭证的（制单系统不是 AR、外部业务号不是 pz_id）。
        public static bool Marked(List<RedoRow> rows, string pzId)
        {
            return Marked(rows, pzId, "AR");
        }

        public static bool Marked(List<RedoRow> rows, string pzId, string flag)
        {
            foreach (RedoRow row in rows)
            {
                if (row.BillCode.Length == 0 || row.BillCode.IndexOf(' ') >= 0 || row.OutSys != flag || row.OutNo != pzId)
                {
                    return true;
                }
            }
            return false;
        }

        // 每一行的来源列都还是本凭证的（制单系统 flag、外部业务号 pz_id）：导入器没有改动过。
        public static bool Owned(List<RedoRow> rows, string pzId)
        {
            return Owned(rows, pzId, "AR");
        }

        public static bool Owned(List<RedoRow> rows, string pzId, string flag)
        {
            foreach (RedoRow row in rows)
            {
                if (row.OutSys != flag || row.OutNo != pzId)
                {
                    return false;
                }
            }
            return rows.Count > 0;
        }

        static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        static object Opt(string text)
        {
            return text == null || text.Length == 0 ? null : text;
        }

        internal static string Money(decimal value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        static string QtyText(decimal value, int digits)
        {
            int places = Math.Max(0, Math.Min(10, digits));
            return decimal.Round(value, places, MidpointRounding.AwayFromZero).ToString("F" + places.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture);
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
