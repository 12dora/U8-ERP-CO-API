using System;
using System.Collections.Generic;

namespace U8Co
{
    // 跑一条 CompatDbSql 语句：名单（名字或对象号）分批装进 @k，逐行回调。
    internal delegate void CompatFetch(string template, IList<string> values, bool ids, Action<Dictionary<string, object>> each);

    // 一个范围的库结构探测：名单里的对象，它们逐层依赖的视图、过程、函数，列、参数、定义、触发器。
    internal sealed class CompatProbeRun
    {
        const string Incomplete = "对象或定义没有读全（探测中被删除，或没有查看定义的权限）";
        readonly CompatFetch _fetch;
        readonly IList<string> _names;
        readonly IList<string> _patterns;
        // 对象号 → 对象。
        readonly Dictionary<string, CompatObj> _objects = new Dictionary<string, CompatObj>(StringComparer.Ordinal);
        // 最后一条语句里还在的表和视图的对象号。
        readonly HashSet<string> _present = new HashSet<string>(StringComparer.Ordinal);
        bool _incomplete;

        public CompatProbeRun(CompatFetch fetch, IList<string> names, IList<string> patterns)
        {
            _fetch = fetch;
            _names = names;
            _patterns = patterns;
        }

        // 全部读全才填进 scope：定义读不到或对象中途消失时只记 Error，不把残缺的内容当成 U8 的状态。
        public void Fill(CompatScope scope)
        {
            _fetch(CompatDbSql.Objects, _names, false, Watch);
            _fetch(CompatDbSql.ObjectsLike, _patterns, false, Watch);
            Uses();
            _fetch(CompatDbSql.Columns, Ids(delegate(CompatObj o) { return IsTabular(o); }), true, Column);
            _fetch(CompatDbSql.Params, Ids(delegate(CompatObj o) { return o.Parts != null && !IsTabular(o); }), true, Param);
            _fetch(CompatDbSql.Bodies, Ids(delegate(CompatObj o) { return o.IsModule && o.Hash == null; }), true, Body);
            List<string> tabular = Ids(delegate(CompatObj o) { return IsTabular(o); });
            _fetch(CompatDbSql.Triggers, tabular, true, Trigger);
            _incomplete |= !_present.IsSupersetOf(tabular);
            SortedDictionary<string, object> items = CompatScope.NewItems();
            foreach (CompatObj obj in _objects.Values)
            {
                Finish(obj, items);
            }
            if (_incomplete)
            {
                scope.Error = Incomplete;
                return;
            }
            scope.Items = items;
            scope.Watched = CompatNames.Set(_names, _patterns);
        }

        void Finish(CompatObj obj, SortedDictionary<string, object> items)
        {
            _incomplete |= obj.IsModule && obj.Hash == null;
            if (obj.Parts == null)
            {
                return;
            }
            if (obj.IsModule)
            {
                obj.Parts[CompatParts.Body] = obj.Hash;
                obj.Parts[CompatParts.Deps] = obj.Closure();
            }
            items[obj.Name] = obj.Parts;
        }

        // 被监控的表和视图：有列和触发器。
        static bool IsTabular(CompatObj obj)
        {
            return obj.Parts != null && (obj.Kind == "table" || obj.Kind == "view");
        }

        List<string> Ids(Predicate<CompatObj> wanted)
        {
            List<string> ids = new List<string>();
            foreach (KeyValuePair<string, CompatObj> pair in _objects)
            {
                if (wanted(pair.Value))
                {
                    ids.Add(pair.Key);
                }
            }
            return ids;
        }

        CompatObj Find(string id)
        {
            CompatObj obj;
            return id != null && _objects.TryGetValue(id, out obj) ? obj : null;
        }

        // 登记一行里的对象；已经登记过的返回那一个。
        CompatObj Add(Dictionary<string, object> row, string kind)
        {
            string id = CompatDbProbe.Cell(row, "oid");
            CompatObj obj = Find(id);
            if (obj == null)
            {
                obj = new CompatObj();
                obj.Name = CompatDbProbe.Cell(row, "n");
                obj.Kind = kind;
                _objects[id] = obj;
            }
            return obj;
        }

        void Watch(Dictionary<string, object> row)
        {
            CompatObj obj = Add(row, CompatDbProbe.KindName(CompatDbProbe.Cell(row, "k")));
            if (obj.Parts == null)
            {
                obj.Parts = new CompatParts();
                obj.Parts[CompatParts.Kind] = obj.Kind;
                if (obj.IsModule && obj.Kind != "view")
                {
                    obj.Parts[CompatParts.Params] = "";
                }
            }
        }

        // 逐层查引用，直到没有新的视图、过程、函数。
        void Uses()
        {
            List<string> level = Ids(delegate(CompatObj o) { return o.IsModule; });
            while (level.Count > 0)
            {
                List<string> next = new List<string>();
                _fetch(CompatDbSql.Deps, level, true, delegate(Dictionary<string, object> row) { Use(row, next); });
                level = next;
            }
        }

        // 引用名字模式匹配的对象的视图由 U8 在那一族表增减时重新生成，定义不比较。
        void Use(Dictionary<string, object> row, List<string> next)
        {
            CompatObj from = Find(CompatDbProbe.Cell(row, "src"));
            if (from.Kind == "view" && CompatNames.Covers(_patterns, CompatDbProbe.Cell(row, "n")))
            {
                from.Hash = CompatFacts.NotCompared;
            }
            string kind = CompatDbProbe.KindName(CompatDbProbe.Cell(row, "k"));
            if (kind == null || kind == "table")
            {
                return;
            }
            string id = CompatDbProbe.Cell(row, "oid");
            if (Find(id) == null)
            {
                next.Add(id);
            }
            from.Uses.Add(Add(row, kind));
        }

        void Column(Dictionary<string, object> row)
        {
            Find(CompatDbProbe.Cell(row, "oid")).Parts["." + CompatDbProbe.Cell(row, "col")] = CompatDbProbe.Cell(row, "d") ?? "";
        }

        // 参数按序号到达，依次接在后面。
        void Param(Dictionary<string, object> row)
        {
            CompatParts parts = Find(CompatDbProbe.Cell(row, "oid")).Parts;
            string known = (string)parts[CompatParts.Params];
            parts[CompatParts.Params] = (known.Length == 0 ? "" : known + ", ")
                + CompatDbProbe.ParamText(CompatDbProbe.Cell(row, "n"), CompatDbProbe.Cell(row, "d"));
        }

        // 定义文本到一行就算摘要，不留原文。
        void Body(Dictionary<string, object> row)
        {
            Find(CompatDbProbe.Cell(row, "oid")).Hash = CompatDbProbe.BodyText(row);
        }

        // 每个还在的表和视图至少一行，没有触发器的 trg 为空。
        void Trigger(Dictionary<string, object> row)
        {
            string id = CompatDbProbe.Cell(row, "oid");
            _present.Add(id);
            string name = CompatDbProbe.Cell(row, "trg");
            if (name == null)
            {
                return;
            }
            string body = CompatDbProbe.BodyText(row);
            _incomplete |= body == null;
            Find(id).Parts["#trigger." + name] = CompatDbProbe.Cell(row, "s") + " " + body;
        }
    }
}
