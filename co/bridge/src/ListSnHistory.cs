using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // stock/serial_history：一个序列号经过的单据，按单据日期、单据类别、单据主键、行主键排列，按游标分页。
    // 来源见 ListSnSources。账套里没有的表跳过。
    internal static class ListSnHistory
    {
        const string TablesSql = "SELECT name FROM sys.tables WHERE schema_id = SCHEMA_ID(N'dbo') AND name IN ";

        // 游标：日期 8 位、类别序号 3 位、单据主键、行主键、明细主键各 10 位，整串可比较。
        internal const int CursorLength = 41;
        const string SeekKey = "ISNULL(CONVERT(char(8), u.doc_date, 112), '00000000') "
            + "+ RIGHT('00' + CONVERT(varchar(11), u.seq), 3) "
            + "+ RIGHT('000000000' + CONVERT(varchar(11), ISNULL(u.doc_id, 0)), 10) "
            + "+ RIGHT('000000000' + CONVERT(varchar(11), ISNULL(u.line_id, 0)), 10) "
            + "+ RIGHT('000000000' + CONVERT(varchar(11), u.row_id), 10)";

        const string Head = "SELECT TOP (?) t.source, t.vouch_type, t.doc_type, t.doc_id, t.line_id, t.doc_code, "
            + "CONVERT(varchar(10), t.doc_date, 23) AS doc_date, t.cInvCode AS inv_code, t.cWhCode AS wh_code, "
            + "t.position, t.cInWhCode AS in_wh_code, t.in_position, t.batch, t.memo, t.seek_key FROM (SELECT u.*, ";

        internal static readonly string[] Keys = new string[]
        {
            "source", "vouch_type", "doc_type", "doc_id", "line_id", "doc_code", "doc_date", "inv_code",
            "wh_code", "position", "in_wh_code", "in_position", "batch", "memo"
        };

        public static ApiResult Run(WorkContext ctx, SnArgs args)
        {
            object conn = ctx.Conn;
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            if (StockSnCheck.Enabled(conn))
            {
                List<object> ps = new List<object>();
                string sql = Build(args, Tables(conn), ps, ctx);
                if (sql != null)
                {
                    rows = Rows.Query(conn, sql, ps.ToArray(), args.Page.Limit + 1);
                }
            }
            return Page(rows, args.Page.Limit);
        }

        // 账套里实际存在的来源表，名字不分大小写（键为小写）。
        static HashSet<string> Tables(object conn)
        {
            List<object> names = ListSnSources.Names();
            string marks = "(?" + new StringBuilder().Insert(0, ", ?", names.Count - 1) + ")";
            HashSet<string> found = new HashSet<string>();
            foreach (Dictionary<string, object> row in Rows.Query(conn, TablesSql + marks, names.ToArray(), names.Count))
            {
                found.Add(CoRows.Col(row, "name").ToLowerInvariant());
            }
            return found;
        }

        // 没有可查的来源时返回 null。tables 是小写表名。
        internal static string Build(SnArgs args, HashSet<string> tables, List<object> ps, WorkContext ctx)
        {
            ps.Add(args.Page.Limit + 1);
            List<string> parts = new List<string>();
            string stock = StockPart(args, tables, ps, ctx);
            if (stock != null)
            {
                parts.Add(stock);
            }
            DocParts(parts, args, tables, ps, ctx);
            if (parts.Count == 0)
            {
                return null;
            }
            StringBuilder sb = new StringBuilder(Head);
            sb.Append(SeekKey).Append(" AS seek_key FROM (").Append(string.Join(" UNION ALL ", parts.ToArray()));
            sb.Append(") u) t");
            if (args.Cursor != null)
            {
                sb.Append(" WHERE t.seek_key > ?");
                ps.Add(args.Cursor);
            }
            sb.Append(" ORDER BY t.seek_key");
            return sb.ToString();
        }

        // 库存、质量单据的行：合并后按本路由的规则过滤（仓库、调拨调入仓库、存货）。
        static string StockPart(SnArgs args, HashSet<string> tables, List<object> ps, WorkContext ctx)
        {
            StringBuilder union = new StringBuilder();
            for (int i = 0; i < ListSnSources.Stock.Length; i++)
            {
                SnStockSource source = ListSnSources.Stock[i];
                if (!tables.Contains(source.Detail.ToLowerInvariant()))
                {
                    continue;
                }
                union.Append(union.Length == 0 ? "" : " UNION ALL ");
                StockBranch(union, i, source, tables.Contains(source.Head.ToLowerInvariant()));
                Match(union, ps, args);
            }
            if (union.Length == 0)
            {
                return null;
            }
            StringBuilder sb = new StringBuilder("SELECT * FROM (").Append(union).Append(") s WHERE 1 = 1");
            PermHook.Where(sb, ps, ctx, "s");
            return sb.ToString();
        }

        // 单据上的行：没有该单据查询权限的来源整个跳过，其余按该单据的数据权限过滤。
        static void DocParts(List<string> parts, SnArgs args, HashSet<string> tables, List<object> ps, WorkContext ctx)
        {
            PermContext p = ctx == null ? null : PermCheck.Of(ctx);
            for (int i = 0; i < ListSnSources.Docs.Length; i++)
            {
                SnDocSource source = ListSnSources.Docs[i];
                PermRule rule = PermRegistry.ForKey(source.Rule);
                if (!Present(tables, source) || (p != null && !p.HasAny(rule.Auths)))
                {
                    continue;
                }
                StringBuilder sb = new StringBuilder();
                DocBranch(sb, ListSnSources.Stock.Length + i, source);
                Match(sb, ps, args);
                if (source.Cond != null)
                {
                    sb.Append(" AND ").Append(source.Cond);
                }
                PermSql.AppendRows(sb, ps, p, rule, "h", "l");
                parts.Add(sb.ToString());
            }
        }

        static bool Present(HashSet<string> tables, SnDocSource source)
        {
            return tables.Contains(source.Detail.ToLowerInvariant())
                && Array.TrueForAll(source.Tables, delegate(string name) { return tables.Contains(name.ToLowerInvariant()); });
        }

        static void Match(StringBuilder sb, List<object> ps, SnArgs args)
        {
            sb.Append(" WHERE d.cInvSN = ?");
            ps.Add(args.Sn);
            if (args.Page.Inv != null)
            {
                sb.Append(" AND d.cInvCode = ?");
                ps.Add(args.Page.Inv);
            }
        }

        // 一张库存序列号明细表的查询。各来源的列名和次序相同。
        static void StockBranch(StringBuilder sb, int seq, SnStockSource source, bool head)
        {
            sb.Append("SELECT N'").Append(source.Detail).Append("' AS source, ");
            sb.Append(source.VouchType == null ? "CAST(NULL AS nvarchar(10))" : "N'" + source.VouchType + "'");
            sb.Append(" AS vouch_type, CAST(NULL AS nvarchar(40)) AS doc_type, d.AutoID AS row_id, ");
            sb.Append("d.iVouchID AS doc_id, d.iVouchsID AS line_id, ").Append(HeadColumns(source, head));
            sb.Append(", ").Append(seq).Append(" AS seq, d.cInvCode AS cInvCode, ").Append(Places(source.VouchType));
            sb.Append(", d.cBatch AS batch, d.csnmemo AS memo FROM ").Append(source.Detail).Append(" d");
            if (head)
            {
                sb.Append(" LEFT JOIN ").Append(source.Head).Append(" m ON m.").Append(source.Key).Append(" = d.iVouchID");
            }
        }

        static void DocBranch(StringBuilder sb, int seq, SnDocSource source)
        {
            sb.Append("SELECT N'").Append(source.Detail).Append("' AS source, ").Append(source.Columns);
            sb.Append(", ").Append(seq).Append(" AS seq, d.cInvCode AS cInvCode, ").Append(Places(null));
            sb.Append(", d.cBatch AS batch, d.csnmemo AS memo").Append(source.From);
        }

        // 仓库、货位列和权限判断用的调入仓库 perm_in_wh。调拨单（12）分调出、调入两仓两位，货位调整单（19）分调出、调入
        // 两个货位。只有调拨单的 perm_in_wh 取调入仓库（空值按无权处理），其他单据取本行仓库。
        static string Places(string vouchType)
        {
            if (vouchType == "12")
            {
                return "d.cOutWhCode AS cWhCode, d.cInWhCode AS cInWhCode, "
                    + "d.cOutPosition AS position, d.cInPosition AS in_position, d.cInWhCode AS perm_in_wh";
            }
            const string OneWh = "d.cWhCode AS cWhCode, CAST(NULL AS nvarchar(20)) AS cInWhCode, ";
            const string PermWh = ", d.cWhCode AS perm_in_wh";
            return vouchType == "19"
                ? OneWh + "d.cOutPosition AS position, d.cInPosition AS in_position" + PermWh
                : OneWh + "d.cPosition AS position, CAST(NULL AS nvarchar(40)) AS in_position" + PermWh;
        }

        static string HeadColumns(SnStockSource source, bool head)
        {
            string code = head && source.Code != null ? "m." + source.Code : "CAST(NULL AS nvarchar(60))";
            string date = head ? "m." + source.Date : "CAST(NULL AS datetime)";
            return code + " AS doc_code, " + date + " AS doc_date";
        }

        // rows 至多 limit + 1 行；多出的一行只表示还有下一页。
        internal static ApiResult Page(List<Dictionary<string, object>> rows, int limit)
        {
            int take = Math.Min(rows.Count, limit);
            List<object> items = new List<object>(take);
            object next = null;
            for (int i = 0; i < take; i++)
            {
                Dictionary<string, object> item = new Dictionary<string, object>(Keys.Length);
                for (int k = 0; k < Keys.Length; k++)
                {
                    object value;
                    rows[i].TryGetValue(Keys[k], out value);
                    item[Keys[k]] = value;
                }
                item["doc_type"] = DocType(item);
                items.Add(item);
                rows[i].TryGetValue("seek_key", out next);
            }
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["ok"] = true;
            result["items"] = items;
            result["next"] = rows.Count > limit ? next : null;
            return ApiResult.Ok(result);
        }

        // 表头查到单据号时才认定单据类型：同一张明细表也会记其他单据（如库存期初）。
        // 库存单据按短码认，单据来源的类型由查询给出。
        internal static string DocType(Dictionary<string, object> item)
        {
            if (item["doc_code"] == null)
            {
                return null;
            }
            string source = item["source"] as string;
            return source != null && source.StartsWith("ST_", StringComparison.Ordinal)
                ? ListPositionMoves.DocType(item["vouch_type"] as string)
                : item["doc_type"] as string;
        }
    }
}
