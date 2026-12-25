using System;
using System.Collections.Generic;

namespace U8Co
{
    // 兼容性自检离线自检（库结构探测）：按给定的目录行跑 CompatProbeRun，核对依赖、名字里有分隔符的对象、
    // U8 自己改写的视图、加密的与读不到的定义。不连库。
    internal static class CompatSelfTestProbe
    {
        public static void Run()
        {
            CheckClosure();
            CheckNames();
            CheckRebuilt();
            CheckIncomplete();
            CheckSearch();
        }

        // 语句 → 行；行写成 "列=值|列=值"。
        sealed class Catalog
        {
            readonly Dictionary<string, List<Dictionary<string, object>>> _rows =
                new Dictionary<string, List<Dictionary<string, object>>>();
            public string[] Patterns = new string[] { "grp%" };

            public Catalog Add(string sql, params string[] rows)
            {
                List<Dictionary<string, object>> list;
                if (!_rows.TryGetValue(sql, out list))
                {
                    list = new List<Dictionary<string, object>>();
                    _rows[sql] = list;
                }
                foreach (string row in rows)
                {
                    Dictionary<string, object> map = new Dictionary<string, object>();
                    foreach (string cell in row.Split('|'))
                    {
                        int cut = cell.IndexOf('=');
                        map[cell.Substring(0, cut)] = cell.Substring(cut + 1);
                    }
                    list.Add(map);
                }
                return this;
            }

            // 按对象号查的语句只回这一批里的对象，同真实语句。
            void Fetch(string sql, IList<string> values, bool ids, Action<Dictionary<string, object>> each)
            {
                List<Dictionary<string, object>> list;
                if (!_rows.TryGetValue(sql, out list))
                {
                    return;
                }
                foreach (Dictionary<string, object> row in list)
                {
                    object id = row[sql == CompatDbSql.Deps ? "src" : "oid"];
                    if (!ids || values.Contains((string)id))
                    {
                        each(row);
                    }
                }
            }

            public CompatScope Probe()
            {
                CompatScope scope = new CompatScope();
                new CompatProbeRun(Fetch, new string[] { "V1" }, Patterns).Fill(scope);
                return scope;
            }
        }

        // V1 → B1 → B2 → B1（环），B2 → V1；W1 是工作表。
        static Catalog Views()
        {
            return new Catalog().Add(CompatDbSql.Objects, "oid=1|n=V1|k=V")
                .Add(CompatDbSql.Columns, "oid=1|col=a|d=int")
                .Add(CompatDbSql.Deps, "src=1|oid=2|n=Base.View|k=V", "src=1|oid=9|n=W1|k=U", "src=2|oid=3|n=B2|k=FN",
                    "src=3|oid=2|n=Base.View|k=V", "src=3|oid=1|n=V1|k=V")
                .Add(CompatDbSql.Bodies, "oid=1|def=one", "oid=3|def=three").Add(CompatDbSql.Triggers, "oid=1");
        }

        static Dictionary<string, object> Deps(CompatScope scope)
        {
            return (Dictionary<string, object>)((CompatParts)scope.Items["V1"])[CompatParts.Deps];
        }

        // 依赖按目录里的原名列在被监控对象上，表和自己不列，依赖的对象不另成条目。
        static void CheckClosure()
        {
            CompatScope scope = Views().Add(CompatDbSql.Bodies, "oid=2|def=two").Probe();
            Dictionary<string, object> deps = Deps(scope);
            True("closure", scope.Error == null && scope.Items.Count == 1 && deps.Count == 2
                && (string)deps["dbo.Base.View"] == CompatDbProbe.BodyText(Row("def", "two")) && deps.ContainsKey("dbo.B2"));
            True("closure watched", scope.Watched.SetEquals(new string[] { "V1", "grp%" }));
        }

        // 名字里有 .、(、# 的对象：不同对象的列不混在一起，输出的键也不同；普通名字的键照旧。
        static void CheckNames()
        {
            CompatScope scope = new Catalog().Add(CompatDbSql.ObjectsLike, "oid=1|n=grp|k=U", "oid=2|n=grp.a|k=U")
                .Add(CompatDbSql.Columns, "oid=1|col=a.b|d=int", "oid=2|col=b|d=char").Add(CompatDbSql.Triggers, "oid=1", "oid=2").Probe();
            True("names", scope.Error == null && (string)((CompatParts)scope.Items["grp"])[".a.b"] == "int"
                && (string)((CompatParts)scope.Items["grp.a"])[".b"] == "char");
            Dictionary<string, object> flat = CompatView.Flat(scope.Items);
            True("names flat", flat.Count == 4 && (string)flat["grp.a.b"] == "int" && (string)flat["[grp.a].b"] == "char"
                && flat.ContainsKey("grp") && flat.ContainsKey("[grp.a]"));
            True("names quoted", CompatParts.KeyOf("a]b", CompatParts.Body) == "a]b#body"
                && CompatParts.KeyOf("a#]b", CompatParts.Body) == "[a#]]b]#body");
        }

        // 引用名字模式匹配的对象的视图：定义不读也不比较，列照记；作为依赖时一样。
        static void CheckRebuilt()
        {
            CompatScope scope = Views().Add(CompatDbSql.Deps, "src=2|oid=8|n=GRP05|k=U").Probe();
            True("rebuilt dependency", scope.Error == null && CompatFacts.NotCompared.Equals(Deps(scope)["dbo.Base.View"])
                && Deps(scope).ContainsKey("dbo.B2"));
            scope = new Catalog().Add(CompatDbSql.Objects, "oid=1|n=V1|k=V").Add(CompatDbSql.Columns, "oid=1|col=a|d=int")
                .Add(CompatDbSql.Deps, "src=1|n=grp07").Add(CompatDbSql.Triggers, "oid=1").Probe();
            CompatParts parts = (CompatParts)scope.Items["V1"];
            True("rebuilt watched", CompatFacts.NotCompared.Equals(parts[CompatParts.Body]) && parts.ContainsKey(".a"));
        }

        // 定义没有返回、或返回了但既没有文本也不是加密的，表在读完列之后被删掉的：整个范围记失败，不当成加密或没有触发器。
        static void CheckIncomplete()
        {
            CompatScope scope = Views().Probe();
            True("body row missing", scope.Items == null && scope.Error != null);
            scope = Views().Add(CompatDbSql.Bodies, "oid=2|mod=2026-01-01").Probe();
            True("body hidden", scope.Items == null && scope.Error != null);
            scope = Views().Add(CompatDbSql.Bodies, "oid=2|enc=1|mod=2026-01-01").Probe();
            True("body encrypted", scope.Error == null && (string)Deps(scope)["dbo.Base.View"] == "encrypted 2026-01-01");
            scope = Views().Add(CompatDbSql.Bodies, "oid=2|def=two").Add(CompatDbSql.Triggers, "oid=1|trg=t|s=enabled").Probe();
            True("trigger hidden", scope.Items == null && scope.Error != null);
            scope = new Catalog().Add(CompatDbSql.ObjectsLike, "oid=1|n=grp1|k=U").Probe();
            True("table dropped", scope.Items == null && scope.Error != null);
            scope = new Catalog().Add(CompatDbSql.ObjectsLike, "oid=1|n=grp1|k=U", "oid=2|n=grp2|k=U")
                .Add(CompatDbSql.Columns, "oid=1|col=a|d=int", "oid=2|col=a|d=int").Add(CompatDbSql.Triggers, "oid=2").Probe();
            True("table dropped late", scope.Items == null && scope.Error != null);
        }

        // 本机 DLL 的查找目录：相对的不看。
        static void CheckSearch()
        {
            True("search relative", CompatAssemblies.SafeCombine(".", "x.dll") == null && CompatAssemblies.SafeCombine("", "x.dll") == null
                && CompatAssemblies.SafeCombine("bin", "x.dll") == null && CompatAssemblies.SafeCombine("C:bin", "x.dll") == null
                && CompatAssemblies.SafeCombine(@"\bin", "x.dll") == null);
        }

        static Dictionary<string, object> Row(string key, string value)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row[key] = value;
            return row;
        }

        static void True(string name, bool ok)
        {
            CompatSelfTest.True("probe " + name, ok);
        }
    }
}
