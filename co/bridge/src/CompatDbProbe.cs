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

    // 库里一个被引用的对象。
    internal sealed class CompatObj
    {
        public string Name;
        public string Kind;
        public int Columns;
    }

    // 账套库结构探测：用调用方给的 ADO 连接（不另外登录），只跑 CompatDbSql 的只读 SELECT。
    // 当前库（db_name()）和 UFSystem（三段名，访问不了记 unknown）各一个范围，只看引用清单（CompatRefs）里真实存在的对象：
    // 表 / 视图：<对象> = table|view，<对象>.<列> = #<第几列> 类型(长度,精度,小数位) null|not null[ identity][ computed]；
    // 过程 / 函数：<对象> = proc|function，<对象>(params) = 有序的「名字 类型[ output]」，<对象>#body = 定义文本的 SHA-256（加密为 encrypted）。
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

        // 日常探测：先取库名；库名都取不到时返回一个没有库名（Name 为 null）的失败范围。
        public static List<CompatScope> Run(object conn, string acc, int year, bool ufSystem, DateTime deadlineUtc)
        {
            string db = DbName(conn, deadlineUtc);
            if (db == null)
            {
                List<CompatScope> list = new List<CompatScope>();
                list.Add(Nameless(acc, year));
                return list;
            }
            return Scopes(conn, db, acc, year, ufSystem, deadlineUtc);
        }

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

        public static List<CompatScope> Scopes(object conn, string db, string acc, int year, bool ufSystem,
            DateTime deadlineUtc)
        {
            List<CompatScope> list = new List<CompatScope>();
            bool system = CompatScope.IsSystemDb(db);
            list.Add(One(conn, system ? UfSystem : db, "", system ? null : acc, system ? 0 : year, deadlineUtc));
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
            scope.Refs = CompatRefs.Version();
            try
            {
                scope.Error = Denied(conn, prefix, deadlineUtc);
                if (scope.Error == null)
                {
                    scope.Items = Inventory(conn, prefix, deadlineUtc);
                }
            }
            catch (CompatTimeoutException)
            {
                throw;
            }
            catch (Exception ex)
            {
                scope.Items = null;
                scope.Error = "探测出错 " + ex.GetType().Name;
            }
            scope.CheckedAt = CompatTime.Now();
            return scope;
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

        static SortedDictionary<string, object> Inventory(object conn, string prefix, DateTime deadlineUtc)
        {
            SortedDictionary<string, object> items = CompatScope.NewItems();
            CompatProbeRun run = new CompatProbeRun(conn, prefix, items, deadlineUtc);
            run.Objects();
            run.Columns();
            run.Params();
            run.Bodies();
            return items;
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

        internal static string BodyHash(string definition)
        {
            return definition == null ? "encrypted" : Crypto.Hex(Crypto.Sha256(Encoding.UTF8.GetBytes(definition)));
        }

        // 一个过程 / 函数的参数：(return) 表示函数返回值。
        internal static string ParamText(string name, string type)
        {
            return (string.IsNullOrEmpty(name) ? "(return)" : name) + " " + (type ?? "");
        }

        // 一列的条目值：#<第几列（从 1 起）> <类型说明>。列序变了也算差异。
        internal static string ColumnText(int position, string definition)
        {
            return "#" + position.ToString(CultureInfo.InvariantCulture) + " " + (definition ?? "");
        }
    }
}
