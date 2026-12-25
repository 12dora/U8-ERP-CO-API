using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 表头、表体之外另有 rowversion 表的单据类型：列表的 ufts 和 changed_since 一并看这些表。
    // 表名和关联条件只来自下表，行版本列都叫 Ufts（别名 x，单据表头别名 h）。
    internal static class ListSince
    {
        // {类型, 接到表头的 FROM … WHERE}。生产订单：计划日期在 mom_morder，子件的已领、已报检数量在 mom_moallocate。
        static readonly string[][] Others = new string[][]
        {
            new string[] { "production_order", "mom_morder x WHERE x.MoId = h.MoId" },
            new string[] { "production_order",
                "mom_orderdetail d3 INNER JOIN mom_moallocate x ON x.MoDId = d3.MoDId WHERE d3.MoId = h.MoId" }
        };

        // own 与各表最大行版本里最大的一个；没有其他表时就是 own。
        public static string Max(ListKind kind, string own)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < Others.Length; i++)
            {
                if (Others[i][0] == kind[ListKind.Name])
                {
                    sb.Append(", ((SELECT MAX(x.Ufts) FROM ").Append(Others[i][1]).Append("))");
                }
            }
            if (sb.Length == 0)
            {
                return own;
            }
            return "(SELECT MAX(v.u) FROM (VALUES (" + own + ")" + sb + ") v(u))";
        }

        // changed_since 条件里追加 OR EXISTS（按关联键查找，不对行版本列做计算）。
        public static void AppendOthers(StringBuilder sb, ListKind kind, string since, List<object> ps)
        {
            for (int i = 0; i < Others.Length; i++)
            {
                if (Others[i][0] == kind[ListKind.Name])
                {
                    sb.Append(" OR EXISTS (SELECT 1 FROM ").Append(Others[i][1]).Append(" AND x.Ufts")
                        .Append(ListSql.Newer).Append(")");
                    ps.Add(since);
                }
            }
        }
    }
}
