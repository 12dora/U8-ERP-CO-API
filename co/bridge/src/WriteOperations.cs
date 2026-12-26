using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 写入操作目录（内嵌资源 res/write-operations.json，与 API 同一份）：每个操作由 U8 组件还是受控 SQL 完成、有哪些真实执行的回归用例。
    // id 是 <路由>[#<action>][:<单据类型、档案或 AR / AP 侧>][<-<来源>]，路由是 /u8co/v1/ 之后的部分；由请求算 id 见 WriteOperationIds。
    // 只读账套上能否用 readOnlyExceptions 开放只看这里：U8 组件完成且有用例，或标了 kept（目录建立前已可开放的操作）。
    // 目录无效时服务拒绝启动，--selftest 失败。
    internal static class WriteOperations
    {
        internal const string Resource = "res/write-operations.json";
        const int SchemaVersion = 1;
        static readonly Regex IdShape = new Regex("^([^#:<]+)(?:#([^:<]+))?(?::([^:<]+))?(?:<-([^<]+))?\\z", RegexOptions.CultureInvariant);
        static readonly string[] RowKeys = new string[] { "id", "by", "cases", "kept", "note", "switch" };
        static readonly Lazy<Book> Current = new Lazy<Book>(delegate { return Parse(EmbeddedText.Read(Resource)); });

        // 一条路由的 id 里出现过的 action、类型、来源（不含 + 后缀）。
        internal sealed class Parts
        {
            public readonly HashSet<string> Actions = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> Kinds = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> Sources = new HashSet<string>(StringComparer.Ordinal);
        }

        internal sealed class Book
        {
            // id → 不能开放的原因；可以开放为 null。
            public readonly Dictionary<string, string> Rows = new Dictionary<string, string>(StringComparer.Ordinal);
            // id → 桥配置开关：开关为 false 时这个操作改由受控 SQL 写入，不能用 open 开放。
            public readonly Dictionary<string, string> Switches = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, Parts> Routes = new Dictionary<string, Parts>(StringComparer.Ordinal);
            // 单据类型、路由族和操作词的中文名称（目录的 labels 段），按目录里的顺序。
            public readonly List<KeyValuePair<string, string>> TypeLabels = new List<KeyValuePair<string, string>>();
            public readonly List<KeyValuePair<string, string>> OpLabels = new List<KeyValuePair<string, string>>();
        }

        internal static List<KeyValuePair<string, string>> TypeLabels()
        {
            return Current.Value.TypeLabels;
        }

        internal static List<KeyValuePair<string, string>> OpLabels()
        {
            return Current.Value.OpLabels;
        }

        // 规则里的类型、操作的中文名称："*" 是通配，没有登记的原样返回。
        internal static string TypeLabel(string type)
        {
            return type == "*" ? "全部单据与业务" : LabelOf(Current.Value.TypeLabels, type);
        }

        internal static string OpLabel(string op)
        {
            return op == "*" ? "全部操作" : LabelOf(Current.Value.OpLabels, op);
        }

        static string LabelOf(List<KeyValuePair<string, string>> labels, string key)
        {
            foreach (KeyValuePair<string, string> pair in labels)
            {
                if (pair.Key == key)
                {
                    return pair.Value;
                }
            }
            return key;
        }

        // 目录里每个编号的 { 路由, action, 单据类型 }，不含 + 后缀；没有的部分为空串。
        internal static IEnumerable<string[]> Shapes()
        {
            foreach (string id in Ids())
            {
                Match found = IdShape.Match(id);
                yield return new string[] { found.Groups[1].Value, found.Groups[2].Value.Split('+')[0], found.Groups[3].Value.Split('+')[0] };
            }
        }

        // 启动时显式调用：目录缺失或无效时抛 InvalidOperationException。
        internal static void Load()
        {
            GC.KeepAlive(Current.Value);
        }

        internal static ICollection<string> Ids()
        {
            return Current.Value.Rows.Keys;
        }

        internal static bool Listed(string id)
        {
            return id != null && Current.Value.Rows.ContainsKey(id);
        }

        internal static bool Openable(string id)
        {
            return ClosedReason(id) == null;
        }

        // 不能开放的原因；可以开放返回 null。
        internal static string ClosedReason(string id)
        {
            string reason;
            return id != null && Current.Value.Rows.TryGetValue(id, out reason) ? reason : "写入操作目录里没有这个编号";
        }

        // 按桥的配置不能用 open 开放的原因；可以开放返回 null。map 是 config.json。
        internal static string ClosedReason(string id, Dictionary<string, object> map)
        {
            string name;
            string reason = ClosedReason(id);
            if (reason != null || !Current.Value.Switches.TryGetValue(id, out name))
            {
                return reason;
            }
            return false.Equals(Requests.Field(map, name)) ? name + " 为 false 时由受控 SQL 写入" : null;
        }

        // 目录里没有这条路由时为 null。
        internal static Parts PartsOf(string route)
        {
            Parts parts;
            return route != null && Current.Value.Routes.TryGetValue(route, out parts) ? parts : null;
        }

        // 解析与校验（--selftest 直接测）。
        internal static Book Parse(string json)
        {
            Dictionary<string, object> root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            object[] rows = Requests.Field(root, "operations") as object[];
            if (rows == null || rows.Length == 0 || !SchemaVersion.Equals(Requests.Field(root, "version")))
            {
                throw Bad("version 或 operations 不对");
            }
            Book book = new Book();
            Dictionary<string, object> labels = Requests.Field(root, "labels") as Dictionary<string, object>;
            AddLabels(book.TypeLabels, Requests.Field(labels, "types"));
            AddLabels(book.OpLabels, Requests.Field(labels, "ops"));
            for (int i = 0; i < rows.Length; i++)
            {
                AddRow(book, rows[i] as Dictionary<string, object>, i + 1);
            }
            return book;
        }

        static void AddLabels(List<KeyValuePair<string, string>> into, object section)
        {
            Dictionary<string, object> map = section as Dictionary<string, object>;
            if (map == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> pair in map)
            {
                into.Add(new KeyValuePair<string, string>(pair.Key, Convert.ToString(pair.Value)));
            }
        }

        static void AddRow(Book book, Dictionary<string, object> row, int number)
        {
            string id = Requests.Field(row, "id") as string;
            Match shape = IdShape.Match(id ?? "");
            if (!shape.Success || book.Rows.ContainsKey(id))
            {
                throw Bad("第 " + number.ToString() + " 行的 id 不对或重复");
            }
            CheckRow(id, row);
            book.Rows.Add(id, ReasonOf(row));
            if (row.ContainsKey("switch"))
            {
                book.Switches.Add(id, (string)row["switch"]);
            }
            Parts parts;
            string route = shape.Groups[1].Value;
            if (!book.Routes.TryGetValue(route, out parts))
            {
                parts = new Parts();
                book.Routes.Add(route, parts);
            }
            AddPart(parts.Actions, shape.Groups[2]);
            AddPart(parts.Kinds, shape.Groups[3]);
            AddPart(parts.Sources, shape.Groups[4]);
        }

        static void CheckRow(string id, Dictionary<string, object> row)
        {
            foreach (string key in row.Keys)
            {
                if (Array.IndexOf(RowKeys, key) < 0)
                {
                    throw Bad(id + " 含未知字段 " + key);
                }
            }
            string by = Requests.Field(row, "by") as string;
            object[] cases = Requests.Field(row, "cases") as object[];
            if ((by != "u8" && by != "sql") || cases == null)
            {
                throw Bad(id + " 的 by 须是 u8 或 sql，cases 须是数组");
            }
            for (int i = 0; i < cases.Length; i++)
            {
                if (string.IsNullOrEmpty(cases[i] as string))
                {
                    throw Bad(id + " 的 cases 须是用例名");
                }
            }
            if (row.ContainsKey("kept") && !true.Equals(row["kept"]))
            {
                throw Bad(id + " 的 kept 只能是 true");
            }
        }

        static string ReasonOf(Dictionary<string, object> row)
        {
            if (row.ContainsKey("kept"))
            {
                return null;
            }
            if ((string)row["by"] != "u8")
            {
                return "由受控 SQL 写入，不是 U8 组件";
            }
            return ((object[])row["cases"]).Length > 0 ? null : "没有真实执行过的回归用例";
        }

        static void AddPart(HashSet<string> values, Group part)
        {
            if (part.Success)
            {
                values.Add(part.Value.Split('+')[0]);
            }
        }

        static InvalidOperationException Bad(string text)
        {
            return new InvalidOperationException("写入操作目录 " + Resource + " 无效：" + text);
        }
    }
}
