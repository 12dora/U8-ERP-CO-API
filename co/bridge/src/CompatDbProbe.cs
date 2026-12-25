using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace U8Co
{
    // 探测超过预算或 ADO 命令超时：日常顺带探测记成 unknown，compat/check 回 503 busy_timeout。
    internal sealed class CompatTimeoutException : Exception
    {
        public CompatTimeoutException()
            : base("兼容性自检超时")
        {
        }
    }

    // 账套库结构探测：用调用方给的 ADO 连接（不另外登录），只跑 CompatDbSql 的只读 SELECT。
    // 当前库（db_name()）和 UFSystem（三段名，访问不了记 unknown）各一个范围，只看引用清单（CompatRefs）里真实存在的对象，
    // 每个对象一条，各项见 CompatParts：
    // 表 / 视图：kind = table|view，.<列> = 类型(长度,精度,小数位) null|not null[ identity][ computed]，
    // #trigger.<触发器> = enabled|disabled <定义>；
    // 过程 / 函数：kind = proc|function，(params) = 有序的「名字 类型[ output]」；
    // 视图 / 过程 / 函数：#body = <定义>，#deps = {逐层依赖的视图、过程、函数: <定义>}（CompatObj.Closure）。
    // <定义> 是定义文本的 SHA-256（BodyText）。
    // 条目的内容或写法变了要提高 CompatJson.Format：旧基线不能再拿来比较。
    // 每条语句的命令超时 = min(45 秒, 剩余预算)，剩余不到 2 秒不再开始；超了抛 CompatTimeoutException。
    // 结果逐行处理（定义文本到一行算一行的摘要，不留原文）。没有 VIEW DEFINITION 权限时记 unknown 与原因。
    // 驱动的异常文本可能带连接信息，任何出错只记类型名。
    internal static class CompatDbProbe
    {
        public const string UfSystem = "UFSystem";
        internal const int BatchChars = 3900;
        const int MaxCommandSeconds = 45;
        // ADO / SQLOLEDB 的命令超时（DB_E_ABORTLIMITREACHED）。
        const int TimeoutHr = unchecked((int)0x80040E31);

        // 库名都取不到时的失败范围，Name 为 null。
        internal static CompatScope Nameless(string acc, int year)
        {
            CompatScope scope = CompatScope.Failed(null, "探测出错 无法取得库名");
            scope.Acc = acc;
            scope.Year = year;
            return scope;
        }

        // 当前库名；出错（超时除外）返回 null。
        public static string DbName(object conn, DateTime deadlineUtc)
        {
            try
            {
                string db = null;
                Each(conn, CompatDbSql.DbName, null, deadlineUtc, delegate(Dictionary<string, object> row)
                {
                    db = Cell(row, "n");
                });
                return string.IsNullOrEmpty(db) ? null : db;
            }
            catch (CompatTimeoutException)
            {
                throw;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // db 是当前库名，为 null 时不探测当前库；ufSystem 为 true 时另外探测 UFSystem。
        public static List<CompatScope> Scopes(object conn, string db, string acc, int year, bool ufSystem,
            DateTime deadlineUtc)
        {
            List<CompatScope> list = new List<CompatScope>();
            bool system = CompatScope.IsSystemDb(db);
            if (db != null)
            {
                list.Add(One(conn, system ? UfSystem : db, "", system ? null : acc, system ? 0 : year, deadlineUtc));
            }
            if (ufSystem && !system)
            {
                list.Add(One(conn, UfSystem, UfSystem + ".", null, 0, deadlineUtc));
            }
            return list;
        }

        // 一条语句的命令超时（秒）：min(45, 剩余整秒)；剩余不到 2 秒抛 CompatTimeoutException。
        internal static int CommandSeconds(DateTime deadlineUtc, DateTime nowUtc)
        {
            double left = (deadlineUtc - nowUtc).TotalMilliseconds;
            if (left < CompatRun.MinStartMs)
            {
                throw new CompatTimeoutException();
            }
            return (int)Math.Min(MaxCommandSeconds, Math.Floor(left / 1000));
        }

        // 一条语句，逐行回调；ADO 命令超时转成 CompatTimeoutException。
        internal static void Each(object conn, string sql, object[] args, DateTime deadlineUtc,
            Action<Dictionary<string, object>> each)
        {
            int seconds = CommandSeconds(deadlineUtc, DateTime.UtcNow);
            try
            {
                Rows.Each(conn, sql, args, seconds, each);
            }
            catch (COMException ex)
            {
                if (ex.ErrorCode == TimeoutHr)
                {
                    throw new CompatTimeoutException();
                }
                throw;
            }
        }

        static CompatScope One(object conn, string key, string prefix, string acc, int year, DateTime deadlineUtc)
        {
            CompatScope scope = new CompatScope();
            scope.Name = key;
            scope.Acc = acc;
            scope.Year = year;
            try
            {
                scope.Error = Denied(conn, prefix, deadlineUtc);
                if (scope.Error == null)
                {
                    CompatFetch fetch = delegate(string template, IList<string> values, bool ids,
                        Action<Dictionary<string, object>> each)
                    {
                        Fetch(conn, Sql(template, prefix), Batches(values, ids), deadlineUtc, each);
                    };
                    new CompatProbeRun(fetch, CompatRefs.Names(), CompatRefs.Patterns()).Fill(scope);
                }
            }
            catch (CompatTimeoutException)
            {
                throw;
            }
            catch (Exception ex)
            {
                scope.Error = "探测出错 " + ex.GetType().Name;
            }
            scope.CheckedAt = scope.Error == null ? CompatTime.Now() : null;
            return scope;
        }

        static List<string> Batches(IList<string> values, bool ids)
        {
            List<string> keys = CompatRefs.Batches(values, BatchChars).ConvertAll<string>(
                delegate(string batch) { return KeyTable(batch, ids); });
            keys.RemoveAll(delegate(string one) { return one == null; });
            return keys;
        }

        static void Fetch(object conn, string sql, List<string> keyTables, DateTime deadlineUtc,
            Action<Dictionary<string, object>> each)
        {
            for (int i = 0; i < keyTables.Count; i++)
            {
                Each(conn, keyTables[i] + sql, null, deadlineUtc, each);
            }
        }

        // 一批 ",A,B," 拆开去重，拼成装表变量 @k 的语句；名字只收标识符字符和 %、对象号只收数字，其他值丢弃。全被丢弃时返回 null。
        internal static string KeyTable(string batch, bool ids)
        {
            StringBuilder sb = new StringBuilder(ids ? CompatDbSql.IdKeys : CompatDbSql.NameKeys);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            string[] parts = batch.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string v = parts[i];
                if (v.Length == 0 || v.Length > 128 || !Safe(v, ids) || !seen.Add(v))
                {
                    continue;
                }
                sb.Append(seen.Count > 1 ? "," : "").Append(ids ? "(" + v + ")" : "(N'" + v + "')");
            }
            return seen.Count == 0 ? null : sb.Append(";\n").ToString();
        }

        static bool Safe(string v, bool ids)
        {
            for (int i = 0; i < v.Length; i++)
            {
                char c = v[i];
                bool digit = c >= '0' && c <= '9';
                if (!digit && (ids || !NameChar(c)))
                {
                    return false;
                }
            }
            return true;
        }

        static bool NameChar(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_' || c == '%';
        }

        static string Denied(object conn, string prefix, DateTime deadlineUtc)
        {
            Dictionary<string, object> row = null;
            string sql = prefix.Length == 0 ? CompatDbSql.CurrentAccess : CompatDbSql.SystemAccess;
            Each(conn, sql, null, deadlineUtc, delegate(Dictionary<string, object> r)
            {
                row = row ?? r;
            });
            return AccessProblem(prefix.Length > 0, row);
        }

        internal static string AccessProblem(bool system, Dictionary<string, object> row)
        {
            if (system && (row == null || !"1".Equals(Cell(row, "a"))))
            {
                return "无法访问 UFSystem";
            }
            return row != null && "1".Equals(Cell(row, "p")) ? null : "缺少 VIEW DEFINITION 权限";
        }

        internal static string Cell(Dictionary<string, object> row, string key)
        {
            object value;
            return row != null && row.TryGetValue(key, out value) ? value as string : null;
        }

        internal static string KindName(string type)
        {
            switch ((type ?? "").Trim().ToUpperInvariant())
            {
                case "U":
                    return "table";
                case "V":
                    return "view";
                case "P":
                    return "proc";
                case "FN":
                case "IF":
                case "TF":
                    return "function";
                default:
                    return null;
            }
        }

        internal static string Sql(string template, string prefix)
        {
            return string.Format(CultureInfo.InvariantCulture, template, prefix);
        }

        // 一行的定义：文本的 SHA-256，换行统一为 LF，去掉首尾空白。目录里标明加密的没有文本，用对象的修改时间代替。
        // 两者都不是（没有权限、对象刚被删除）返回 null。
        internal static string BodyText(Dictionary<string, object> row)
        {
            string definition = Cell(row, "def");
            if (definition == null)
            {
                return "1".Equals(Cell(row, "enc")) ? "encrypted " + Cell(row, "mod") : null;
            }
            string text = definition.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            return Crypto.Hex(Crypto.Sha256(Encoding.UTF8.GetBytes(text)));
        }

        // 一个过程 / 函数的参数：(return) 表示函数返回值。
        internal static string ParamText(string name, string type)
        {
            return (string.IsNullOrEmpty(name) ? "(return)" : name) + " " + (type ?? "");
        }
    }
}
