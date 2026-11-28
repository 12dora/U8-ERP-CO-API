using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 一个范围的库结构探测四步：对象（按引用清单分批）、列、参数、定义文本（按对象号分批）。每批一条语句（先装表变量 @k 再关联），结果逐行写进条目。
    internal sealed class CompatProbeRun
    {
        readonly object _conn;
        readonly string _prefix;
        readonly SortedDictionary<string, object> _items;
        readonly DateTime _deadline;
        readonly Dictionary<string, CompatObj> _objects = new Dictionary<string, CompatObj>(StringComparer.Ordinal);
        readonly List<string> _tables = new List<string>();
        readonly List<string> _code = new List<string>();
        readonly Dictionary<string, List<string>> _params = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        public CompatProbeRun(object conn, string prefix, SortedDictionary<string, object> items, DateTime deadlineUtc)
        {
            _conn = conn;
            _prefix = prefix;
            _items = items;
            _deadline = deadlineUtc;
        }

        void Fetch(string template, IList<string> values, bool ids, Action<Dictionary<string, object>> each)
        {
            List<string> batches = CompatRefs.Batches(values, CompatDbProbe.BatchChars);
            string sql = CompatDbProbe.Sql(template, _prefix);
            for (int i = 0; i < batches.Count; i++)
            {
                string keys = KeyTable(batches[i], ids);
                if (keys != null)
                {
                    CompatDbProbe.Each(_conn, keys + sql, null, _deadline, each);
                }
            }
        }

        // 一批 ",A,B," 拆开去重，拼成装表变量 @k 的语句；名字只收标识符字符、对象号只收数字，其他值丢弃。全被丢弃时返回 null。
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
                if (!(digit || (!ids && ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_'))))
                {
                    return false;
                }
            }
            return true;
        }

        CompatObj Owner(Dictionary<string, object> row)
        {
            string id = CompatDbProbe.Cell(row, "oid");
            CompatObj obj;
            return id != null && _objects.TryGetValue(id, out obj) ? obj : null;
        }

        public void Objects()
        {
            Fetch(CompatDbSql.Objects, CompatRefs.Names(), false, AddObject);
        }

        void AddObject(Dictionary<string, object> row)
        {
            string id = CompatDbProbe.Cell(row, "oid");
            string name = CompatDbProbe.Cell(row, "n");
            string kind = CompatDbProbe.KindName(CompatDbProbe.Cell(row, "k"));
            if (id == null || name == null || kind == null)
            {
                return;
            }
            CompatObj obj = new CompatObj();
            obj.Name = name;
            obj.Kind = kind;
            _objects[id] = obj;
            _items[name] = kind;
            bool data = kind == "table" || kind == "view";
            (data ? _tables : _code).Add(id);
            if (!data)
            {
                _items[name + "(params)"] = "";
                _items[name + "#body"] = "encrypted";
            }
        }

        // 行按对象号、列号排好；一个对象的列都在同一批里，第几列按到达顺序数。
        public void Columns()
        {
            Fetch(CompatDbSql.Columns, _tables, true, delegate(Dictionary<string, object> row)
            {
                CompatObj obj = Owner(row);
                string col = CompatDbProbe.Cell(row, "col");
                if (obj != null && col != null)
                {
                    obj.Columns++;
                    _items[obj.Name + "." + col] = CompatDbProbe.ColumnText(obj.Columns, CompatDbProbe.Cell(row, "d"));
                }
            });
        }

        public void Params()
        {
            Fetch(CompatDbSql.Params, _code, true, delegate(Dictionary<string, object> row)
            {
                CompatObj obj = Owner(row);
                if (obj == null)
                {
                    return;
                }
                List<string> list;
                if (!_params.TryGetValue(obj.Name, out list))
                {
                    list = new List<string>();
                    _params[obj.Name] = list;
                }
                list.Add(CompatDbProbe.ParamText(CompatDbProbe.Cell(row, "n"), CompatDbProbe.Cell(row, "d")));
            });
            foreach (KeyValuePair<string, List<string>> pair in _params)
            {
                _items[pair.Key + "(params)"] = string.Join(", ", pair.Value.ToArray());
            }
        }

        // 定义文本到一行就算摘要，不留原文。
        public void Bodies()
        {
            Fetch(CompatDbSql.Bodies, _code, true, delegate(Dictionary<string, object> row)
            {
                CompatObj obj = Owner(row);
                if (obj != null)
                {
                    _items[obj.Name + "#body"] = CompatDbProbe.BodyHash(CompatDbProbe.Cell(row, "def"));
                }
            });
        }
    }
}
