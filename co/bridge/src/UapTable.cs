using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace U8Co
{
    internal sealed class UapColumn
    {
        public string Name;
        public string Type;
        public string Caption;
    }

    // 一页结果：行（按列对齐）、本页最后一行的序号、是否还有下一页。
    internal sealed class UapPage
    {
        public List<object[]> Rows = new List<object[]>();
        public int LastRn;
        public bool More;
    }

    // 桥自己的结果表 tempdb..u8co_uap_<guid>：从组件的 UFTmpTable 复制出来并加序号列 u8co_rn，按序号键集翻页。
    // 表名只来自本类生成的 GUID 或核对过格式的组件表名，不来自请求。
    internal static class UapTable
    {
        internal const string RnColumn = "u8co_rn";
        internal const string Prefix = "tempdb..u8co_uap_";
        // 一页序列化后不超过 8 MiB（桥的响应上限），按估算留余量。
        internal const long PageBytes = 6L * 1024 * 1024;
        static readonly Regex OwnName = new Regex(@"\Atempdb\.\.u8co_uap_[0-9a-f]{32}\z", RegexOptions.CultureInvariant);

        const string ColumnSql = "SELECT c.name AS n, t.name AS t FROM tempdb.sys.columns c"
            + " JOIN tempdb.sys.types t ON t.user_type_id=c.user_type_id WHERE c.object_id=OBJECT_ID(?) ORDER BY c.column_id";

        internal static string NewName()
        {
            return Prefix + Guid.NewGuid().ToString("N");
        }

        internal static bool IsOwn(string name)
        {
            return name != null && OwnName.IsMatch(name);
        }

        internal static string Checked(string name)
        {
            if (!IsOwn(name))
            {
                throw new BridgeException(500, "internal", "结果表名无效");
            }
            return name;
        }

        internal static string SelectIntoSql(string src, string dst)
        {
            return "SET NOCOUNT ON; SELECT IDENTITY(int, 1, 1) AS " + RnColumn + ", * INTO " + dst + " FROM " + src;
        }

        internal static string AlterSql(string src, string dst)
        {
            return "SET NOCOUNT ON; SELECT * INTO " + dst + " FROM " + src + "; ALTER TABLE " + dst + " ADD " + RnColumn
                + " int IDENTITY(1, 1) NOT NULL";
        }

        internal static string PageSql(string table)
        {
            return "SELECT TOP (?) * FROM " + Checked(table) + " WHERE " + RnColumn + " > ? ORDER BY " + RnColumn;
        }

        internal static string DropSql(string table)
        {
            return "IF OBJECT_ID(N'" + table + "') IS NOT NULL DROP TABLE " + table;
        }

        // 复制组件结果表，再在序号列上建聚集索引（翻页按序号定位，不每页全表排序）。
        // 组件表有标识列时按它排序插入（INSERT … SELECT … ORDER BY 保证序号与排序一致，标识列 +0 去掉标识属性，
        // 不会出现两个标识列）；没有时行序是组件表的扫描顺序（通常即插入顺序，SQL Server 不保证）。
        // 没有标识列时 SELECT INTO 与「先复制再加标识列」两种都可用（UapConfig.CopyBySelectInto），前者失败时改用后者。
        public static void Copy(object conn, string src, string dst, int timeoutSeconds)
        {
            if (!UapEngine.IsComponentTable(src))
            {
                throw new BridgeException(500, "internal", "组件结果表名无效");
            }
            Checked(dst);
            string idCol;
            List<string> cols = SourceColumns(conn, src, out idCol);
            if (idCol != null)
            {
                Exec(conn, OrderedSql(src, dst, cols, idCol), timeoutSeconds);
            }
            else
            {
                CopyPlain(conn, src, dst, timeoutSeconds);
            }
            Exec(conn, IndexSql(dst), timeoutSeconds);
        }

        static void CopyPlain(object conn, string src, string dst, int timeoutSeconds)
        {
            bool first = UapConfig.CopyBySelectInto;
            try
            {
                Exec(conn, first ? SelectIntoSql(src, dst) : AlterSql(src, dst), timeoutSeconds);
            }
            catch (Exception)
            {
                if (!first)
                {
                    throw;
                }
                Exec(conn, DropSql(dst), 30);
                Exec(conn, AlterSql(src, dst), timeoutSeconds);
            }
        }

        internal static string IndexSql(string dst)
        {
            return "CREATE UNIQUE CLUSTERED INDEX u8co_rn_ix ON " + Checked(dst) + " (" + RnColumn + ")";
        }

        const string SourceSql = "SELECT c.name AS n, CONVERT(varchar(1), c.is_identity) AS i FROM tempdb.sys.columns c"
            + " WHERE c.object_id=OBJECT_ID(?) ORDER BY c.column_id";

        // 组件表的列名；idCol 是它的标识列（没有时 null）。
        static List<string> SourceColumns(object conn, string src, out string idCol)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, SourceSql, new object[] { src }, 5000);
            List<string> cols = new List<string>();
            idCol = null;
            for (int i = 0; i < rows.Count; i++)
            {
                string name = Reports.Text(rows[i], "n");
                if (name == null)
                {
                    continue;
                }
                cols.Add(name);
                if (Reports.Text(rows[i], "i") == "1" && idCol == null)
                {
                    idCol = name;
                }
            }
            return cols;
        }

        internal static string Quote(string name)
        {
            return "[" + name.Replace("]", "]]") + "]";
        }

        // 建空表（标识列 +0 去掉标识属性）→ 加序号列 → 按组件的标识列排序插入。列名来自 tempdb.sys.columns。
        internal static string OrderedSql(string src, string dst, List<string> cols, string idCol)
        {
            List<string> plain = new List<string>();
            List<string> shaped = new List<string>();
            for (int i = 0; i < cols.Count; i++)
            {
                string q = Quote(cols[i]);
                plain.Add(q);
                shaped.Add(cols[i] == idCol ? q + "+0 AS " + q : q);
            }
            string list = string.Join(", ", plain.ToArray());
            return "SET NOCOUNT ON; SELECT TOP 0 " + string.Join(", ", shaped.ToArray()) + " INTO " + dst + " FROM " + src
                + "; ALTER TABLE " + dst + " ADD " + RnColumn + " int IDENTITY(1, 1) NOT NULL; INSERT INTO " + dst + " (" + list
                + ") SELECT " + list + " FROM " + src + " ORDER BY " + Quote(idCol);
        }

        public static List<UapColumn> Columns(object conn, string table)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, ColumnSql, new object[] { Checked(table) }, 5000);
            List<UapColumn> cols = new List<UapColumn>();
            for (int i = 0; i < rows.Count; i++)
            {
                string name = Reports.Text(rows[i], "n");
                if (name == null || string.Equals(name, RnColumn, StringComparison.OrdinalIgnoreCase) || Rows.Hidden(name))
                {
                    continue;
                }
                UapColumn c = new UapColumn();
                c.Name = name;
                c.Type = TypeOf(Reports.Text(rows[i], "t"));
                cols.Add(c);
            }
            return cols;
        }

        static readonly Dictionary<string, string> SqlTypes = BuildTypes();

        static Dictionary<string, string> BuildTypes()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Put(map, "number", "int bigint smallint tinyint decimal numeric money smallmoney float real");
            Put(map, "date", "date");
            Put(map, "datetime", "datetime smalldatetime datetime2 datetimeoffset");
            Put(map, "bool", "bit");
            Put(map, "binary", "binary varbinary image timestamp");
            return map;
        }

        static void Put(Dictionary<string, string> map, string type, string names)
        {
            foreach (string n in names.Split(' '))
            {
                map[n] = type;
            }
        }

        // SQL 类型 → run 的列 type（其余一律 string）。
        internal static string TypeOf(string sqlType)
        {
            string type;
            return SqlTypes.TryGetValue(sqlType ?? "", out type) ? type : "string";
        }

        // 一页：TOP(limit+1) 判断还有没有下一页；估算体积超过 PageBytes 时提前截断（同样给 next）。
        public static UapPage Page(object conn, string table, List<UapColumn> cols, int afterRn, int limit)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, PageSql(table), new object[] { limit + 1, afterRn }, limit + 1);
            UapPage page = new UapPage();
            page.LastRn = afterRn;
            long bytes = 0;
            for (int i = 0; i < rows.Count && i < limit; i++)
            {
                object[] cells = Cells(rows[i], cols);
                bytes += Estimate(cells);
                if (bytes > PageBytes && page.Rows.Count > 0)
                {
                    page.More = true;
                    return page;
                }
                page.Rows.Add(cells);
                page.LastRn = RnOf(rows[i]);
            }
            page.More = rows.Count > limit;
            return page;
        }

        static int RnOf(Dictionary<string, object> row)
        {
            int rn;
            return int.TryParse(Reports.Text(row, RnColumn), NumberStyles.Integer, CultureInfo.InvariantCulture, out rn) ? rn : 0;
        }

        internal static object[] Cells(Dictionary<string, object> row, List<UapColumn> cols)
        {
            object[] cells = new object[cols.Count];
            for (int i = 0; i < cols.Count; i++)
            {
                object raw;
                string text = row.TryGetValue(cols[i].Name, out raw) ? raw as string : null;
                cells[i] = text == null ? null : Cell(text, cols[i].Type);
            }
            return cells;
        }

        // Rows 读出的文本按列类型转：数字成 decimal，布尔成 true/false，日期 yyyy-MM-dd，日期时间 yyyy-MM-ddTHH:mm:ss。
        internal static object Cell(string text, string type)
        {
            switch (type)
            {
                case "number":
                    decimal d;
                    return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? (object)d : text;
                case "bool":
                    return text == "1" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);
                case "date":
                    return text.Length >= 10 ? text.Substring(0, 10) : text;
                case "datetime":
                    return text.Length == 10 ? text + "T00:00:00" : text.Replace(' ', 'T');
                default:
                    return text;
            }
        }

        static long Estimate(object[] cells)
        {
            long n = 2;
            for (int i = 0; i < cells.Length; i++)
            {
                string s = cells[i] as string;
                n += s == null ? 24 : Encoding.UTF8.GetByteCount(s) * 2 + 3;
            }
            return n;
        }

        public static void Drop(object conn, string table)
        {
            Exec(conn, DropSql(Checked(table)), 30);
        }

        // 组件刚给的 UFTmpTable（只删本次 GetSql 返回的那一张，名字核对过格式）。不抛异常。
        public static void DropComponent(string table, UapCall c)
        {
            if (c == null || c.Conn == null || !UapEngine.IsComponentTable(table))
            {
                return;
            }
            try
            {
                Exec(c.Conn, DropSql(table), 30);
            }
            catch (Exception)
            {
            }
        }

        internal static void Exec(object conn, string sql, int timeoutSeconds)
        {
            object cmd = ComUtil.Create("ADODB.Command");
            if (cmd == null)
            {
                throw new BridgeException(503, "com_unavailable", "ADODB 未注册");
            }
            try
            {
                ComUtil.Set(cmd, "ActiveConnection", conn);
                ComUtil.Set(cmd, "CommandText", sql);
                ComUtil.Set(cmd, "CommandTimeout", Math.Max(1, timeoutSeconds));
                ComUtil.Call(cmd, "Execute", new object[0]);
            }
            finally
            {
                ComUtil.Final(cmd);
            }
        }
    }
}
