using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一次快照：库版本号、更新计数合计、新建表数，以及各表的更新计数。
    internal sealed class UapSnap
    {
        public string[] Totals;
        public Dictionary<string, string> Tables = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    // verify_readonly（只限测试账套）：GetSql 前后在请求连接（账套库）上各取一次库版本号、索引更新计数和用户表总数（new_tables_*；不用时间窗，免得运行中途有表滑出窗口误报），
    // 三项都不变才算组件没有写账套库（ok）；另列出更新计数变了的表（changed_tables，只有表名）。U8 登录本身写的是 UFSystem，不在这个库里。
    internal static class UapReadonly
    {
        internal const string SnapSql = "SELECT CONVERT(varchar(30), CAST(@@DBTS AS bigint)) AS d,"
            + " (SELECT CONVERT(varchar(30), ISNULL(SUM(s.user_updates), 0)) FROM sys.dm_db_index_usage_stats s"
            + " WHERE s.database_id=DB_ID()) AS u,"
            + " (SELECT CONVERT(varchar(30), COUNT(*)) FROM sys.objects o WHERE o.type='U') AS t";

        // 各表的索引更新计数（本库、有过更新的表）：前后比较，列出变了的表名。
        internal const string TableSql = "SELECT o.name AS n, CONVERT(varchar(30), SUM(s.user_updates)) AS u"
            + " FROM sys.dm_db_index_usage_stats s JOIN sys.objects o ON o.object_id=s.object_id"
            + " WHERE s.database_id=DB_ID() AND s.user_updates > 0 GROUP BY o.name";

        const int MaxChanged = 20;

        public static UapSnap Snap(object conn)
        {
            Dictionary<string, object> row = Rows.One(conn, SnapSql, null);
            UapSnap s = new UapSnap();
            s.Totals = new string[] { Reports.Text(row, "d") ?? "", Reports.Text(row, "u") ?? "", Reports.Text(row, "t") ?? "" };
            List<Dictionary<string, object>> rows = Rows.Query(conn, TableSql, null, 50000);
            for (int i = 0; i < rows.Count; i++)
            {
                string name = Reports.Text(rows[i], "n");
                if (name != null)
                {
                    s.Tables[name] = Reports.Text(rows[i], "u") ?? "";
                }
            }
            return s;
        }

        public static Dictionary<string, object> Result(UapSnap before, UapSnap after)
        {
            string[] b = before.Totals;
            string[] a = after.Totals;
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["dbts_before"] = Num(b[0]);
            r["dbts_after"] = Num(a[0]);
            r["updates_before"] = Num(b[1]);
            r["updates_after"] = Num(a[1]);
            r["new_tables_before"] = Num(b[2]);
            r["new_tables_after"] = Num(a[2]);
            r["ok"] = b[0] == a[0] && b[1] == a[1] && b[2] == a[2];
            r["changed_tables"] = new List<object>(Changed(before.Tables, after.Tables).ToArray());
            return r;
        }

        // 计数变了或新出现的表名，按名称排序，最多 20 个。
        internal static List<string> Changed(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            List<string> names = new List<string>();
            foreach (KeyValuePair<string, string> pair in after)
            {
                string old;
                if (!before.TryGetValue(pair.Key, out old) || old != pair.Value)
                {
                    names.Add(pair.Key);
                }
            }
            names.Sort(StringComparer.Ordinal);
            return names.Count > MaxChanged ? names.GetRange(0, MaxChanged) : names;
        }

        static object Num(string text)
        {
            long n;
            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? (object)n : null;
        }
    }
}
