using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购、库存单据的 vouchers/load：组件按 U8 视图读出，视图不带的主表列在这里按库里实有的列另查，并进组件返回的表头和
    // 表体行（键名小写，已有非空值不动，不加行）。行版本列转成十进制字符串（同列表的 ufts）。字段权限按同一响应键遮蔽。
    internal static class LoadColumns
    {
        static readonly string[] None = new string[0];
        // 出入库单（rdrecord*）：总账凭证号；表体行版本、供应商。
        static readonly string[] StockHead = new string[] { "cPZID" };
        static readonly string[] StockLine = new string[] { "rowufts", "chVencode" };
        // 采购订单行：行版本、累计接收、到货、合格、退货、拒收数量。
        static readonly string[] OrderLine = new string[]
        {
            "dUfts", "freceivedqty", "freceivednum", "fPoArrQuantity", "fPoArrNum", "fPoValidQuantity", "fPoValidNum",
            "fPoRetQuantity", "fPoRetNum", "fPoRefuseQuantity", "fPoRefuseNum"
        };
        static readonly string[] Rowversions = new string[] { "rowufts", "dUfts" };

        const int Tries = 3;

        // 组件读取与行版本是两次查库：行版本在读取之前取，读完再取一次，变了整张重读；一直在变时带最后一次读取之前的版本，
        // 调用方最多多读一次，不会把新版本配给旧内容。没有行版本列的类型直接读取。
        internal static ApiResult Consistent(WorkContext ctx, VoucherKind kind, int id,
            Func<WorkContext, VoucherKind, int, ApiResult> read)
        {
            string sql = VersionSql(ctx.Conn, kind);
            if (sql == null)
            {
                return read(ctx, kind, id);
            }
            object conn = ctx.Conn;
            return Stable(delegate { return Rows.Query(conn, sql, new object[] { id }, int.MaxValue); },
                delegate { return read(ctx, kind, id); }, kind.LineIdColumn);
        }

        static string VersionSql(object conn, VoucherKind kind)
        {
            string[] head;
            string[] line;
            if (!Of(kind, out head, out line))
            {
                return null;
            }
            string[] versions = Array.FindAll(line, delegate(string c) { return Array.IndexOf(Rowversions, c) >= 0; });
            return Sql(conn, kind.BodyTable, kind.LineIdColumn, kind.BodyFk, versions);
        }

        // 纯流程（--selftest 用）：versions 读各行版本，read 读整张单据。
        internal static ApiResult Stable(Func<List<Dictionary<string, object>>> versions, Func<ApiResult> read, string key)
        {
            List<Dictionary<string, object>> before = versions();
            for (int attempt = 1; ; attempt++)
            {
                ApiResult result = read();
                List<Dictionary<string, object>> after = versions();
                if (Print(before) == Print(after))
                {
                    return result;
                }
                if (attempt == Tries)
                {
                    Stamp(result.Body["lines"] as IList, before, key);
                    return result;
                }
                before = after;
            }
        }

        // 各行版本拼成与行、列顺序无关的一串。
        static string Print(List<Dictionary<string, object>> rows)
        {
            List<string> all = new List<string>();
            for (int i = 0; i < rows.Count; i++)
            {
                List<string> cells = new List<string>();
                foreach (KeyValuePair<string, object> pair in rows[i])
                {
                    cells.Add(pair.Key + "=" + Convert.ToString(pair.Value, CultureInfo.InvariantCulture));
                }
                cells.Sort(StringComparer.Ordinal);
                all.Add(string.Join(",", cells.ToArray()));
            }
            all.Sort(StringComparer.Ordinal);
            return string.Join(";", all.ToArray());
        }

        // 行版本换成 rows 里的值；rows 里没有的行不带行版本。
        static void Stamp(IList lines, List<Dictionary<string, object>> rows, string key)
        {
            for (int i = 0; lines != null && i < lines.Count; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line == null)
                {
                    continue;
                }
                foreach (string name in new List<string>(line.Keys))
                {
                    if (Array.Exists(Rowversions, delegate(string c) { return c.Equals(name, StringComparison.OrdinalIgnoreCase); }))
                    {
                        line.Remove(name);
                    }
                }
            }
            if (lines != null)
            {
                SaleExtraRead.MergeByLine(lines, rows, key, false);
            }
        }

        // 该类型另查的表头列、表体列；不需要另查的类型返回 false。
        internal static bool Of(VoucherKind kind, out string[] head, out string[] line)
        {
            head = None;
            line = None;
            if (kind == null)
            {
                return false;
            }
            if (kind.Name == "purchase_order")
            {
                line = OrderLine;
                return true;
            }
            if (kind.Family != "st" || !kind.HeadTable.StartsWith("rdrecord", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            head = StockHead;
            line = StockLine;
            return true;
        }

        internal static ApiResult Merge(object conn, VoucherKind kind, int id, ApiResult result)
        {
            string[] head;
            string[] line;
            if (!Of(kind, out head, out line))
            {
                return result;
            }
            Dictionary<string, object> target = result.Body["head"] as Dictionary<string, object>;
            string sql = Sql(conn, kind.HeadTable, kind.IdColumn, kind.IdColumn, head);
            if (target != null && sql != null)
            {
                SaleExtraRead.MergeRow(target, Rows.One(conn, sql, new object[] { id }), kind.IdColumn);
            }
            IList lines = result.Body["lines"] as IList;
            sql = Sql(conn, kind.BodyTable, kind.LineIdColumn, kind.BodyFk, line);
            if (lines != null && lines.Count > 0 && sql != null)
            {
                List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { id }, int.MaxValue);
                SaleExtraRead.MergeByLine(lines, rows, kind.LineIdColumn, false);
            }
            return result;
        }

        // 表里一列都没有时 null。
        static string Sql(object conn, string table, string key, string fk, string[] columns)
        {
            if (columns.Length == 0)
            {
                return null;
            }
            return Select(table, key, fk, columns, SaleExtraRead.Columns(conn, table));
        }

        // 纯拼接（--selftest 用）。have 是表里实有的列名（小写）。
        internal static string Select(string table, string key, string fk, string[] columns, HashSet<string> have)
        {
            List<string> parts = new List<string>();
            for (int i = 0; i < columns.Length; i++)
            {
                if (have.Contains(columns[i].ToLowerInvariant()))
                {
                    parts.Add(Expression(columns[i]) + " AS [" + columns[i] + "]");
                }
            }
            if (parts.Count == 0)
            {
                return null;
            }
            return "SELECT [" + key + "], " + string.Join(", ", parts.ToArray()) + " FROM [" + table + "] WHERE [" + fk + "]=?";
        }

        static string Expression(string column)
        {
            string quoted = "[" + column + "]";
            if (Array.IndexOf(Rowversions, column) < 0)
            {
                return quoted;
            }
            return "CONVERT(varchar(20), CONVERT(bigint, " + quoted + "))";
        }
    }
}
