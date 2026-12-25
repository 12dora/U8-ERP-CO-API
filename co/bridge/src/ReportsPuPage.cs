using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 按（单据日期、行 id）升序翻页：inspection_pending、unbilled_receipts 共用。日期按天比较和排序（与游标精度一致）。
    // 游标是（日期、行 id、条件摘要），日期、id 只进 ? 参数；换了报表或过滤条件的游标摘要对不上。
    internal static class ReportsPuPage
    {
        // 影响结果行的全部条件的摘要；编码的先后顺序不算变化，limit 可以换。
        internal static string Mark(string report, PuListArgs a)
        {
            string[] parts = new string[]
            {
                report, a.Kind, a.Stage, a.Basis, a.Opening ? "1" : "0", a.DateFrom, a.DateTo, Set(a.Inv), Set(a.Vendor), Set(a.Wh)
            };
            byte[] raw = Encoding.UTF8.GetBytes(string.Join("\u001f", parts));
            return Crypto.Hex(Crypto.Sha256(raw)).Substring(0, 16);
        }

        static string Set(string[] codes)
        {
            string[] sorted = (string[])codes.Clone();
            Array.Sort(sorted, StringComparer.Ordinal);
            return string.Join("\u001e", sorted);
        }

        // 续读条件；dt、lid 是派生表的日期列和唯一行 id 列。
        internal static void After(StringBuilder sql, List<object> ps, PuListArgs a, string dt, string lid)
        {
            if (a.AfterDate.Length == 0)
            {
                return;
            }
            sql.Append(" AND (").Append(Day(dt)).Append(">CONVERT(date, ?, 23) OR (").Append(Day(dt))
                .Append("=CONVERT(date, ?, 23) AND ").Append(lid).Append(">?))");
            ps.Add(a.AfterDate);
            ps.Add(a.AfterDate);
            ps.Add(a.AfterId);
        }

        internal static void OrderBy(StringBuilder sql, string dt, string lid)
        {
            sql.Append(" ORDER BY ").Append(Day(dt)).Append(", ").Append(lid);
        }

        static string Day(string dt)
        {
            return "CONVERT(date, " + dt + ")";
        }

        // 多取了一行（limit + 1）的结果：截到 limit 行并返回下一页游标；没有下一页返回 null。行里要有 d（日期文本）和 lid。
        internal static string Next(List<Dictionary<string, object>> rows, PuListArgs a)
        {
            if (!SaCalc.Cut(rows, a.Limit))
            {
                return null;
            }
            Dictionary<string, object> last = rows[rows.Count - 1];
            return Reports.Cursor(GlSql.Col(last, "d"), GlSql.Col(last, "lid"), a.Mark);
        }
    }
}
