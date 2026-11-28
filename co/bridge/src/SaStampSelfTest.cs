using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest：销售类单据系统戳记的共用定义与戳记变换（SaStamp）。不连库、不建 COM：
    // 变换跑在内存里的种子行（FakeDom）上，时钟由测试注入。
    internal static class SaStampSelfTest
    {
        const string Now = "2026-11-28 21:41:51.737";
        const string Old = "2026-09-29 00:00:00.000";

        // 与 SaStamp.Names 无关的独立期望名单。
        static readonly string[] Required = new string[] {
            "dcreatesystime", "dmodifysystime", "dverifysystime", "dArverifysystime", "dhclosesystime", "dclosesystime",
            "dmoddate", "cmodifier"
        };

        static int clockReads;

        // 注入的时钟，数读了几次。
        static string Clock()
        {
            clockReads++;
            return Now;
        }

        public static void Run()
        {
            CheckDefinition();
            CheckClock();
            CheckLists();
            CheckCreate();
            CheckCreateSupport();
            CheckModify();
        }

        static void CheckDefinition()
        {
            Expect("stamp count", SaStamp.Names.Length == Required.Length);
            for (int i = 0; i < Required.Length; i++)
            {
                Expect("stamp has " + Required[i], Array.IndexOf(SaStamp.Names, Required[i]) >= 0);
            }
        }

        static void CheckClock()
        {
            Expect("clock ms", SaStamp.Format(SaStamp.ParseSql(" " + Now + " ")) == Now);
            Expect("clock zero ms", SaStamp.Format(SaStamp.ParseSql("2026-11-28 00:00:00.000")) == "2026-11-28 00:00:00.000");
            string[] bad = new string[] { null, "", "2026-11-28", "2026-11-28 21:41:51", "2026-11-28T21:41:51.737", "x" };
            for (int i = 0; i < bad.Length; i++)
            {
                bool refused = false;
                try
                {
                    SaStamp.ParseSql(bad[i]);
                }
                catch (BridgeException)
                {
                    refused = true;
                }
                Expect("clock bad " + i, refused);
            }
        }

        // 复制路径的跳过列表含全部戳记名，并保留各自的主键 / 单号。
        static void CheckLists()
        {
            string[] lists = new string[] { SaleGen.HeadSkip, SaleGen.InvHeadSkip, SaleGen.AppHeadSkip };
            for (int k = 0; k < lists.Length; k++)
            {
                List<string> lower = new List<string>(lists[k].ToLowerInvariant().Split(new char[] { ',' }));
                for (int i = 0; i < Required.Length; i++)
                {
                    Expect("skip " + k + " " + Required[i], lower.Contains(Required[i].ToLowerInvariant()));
                }
            }
            Expect("lists keep ids", SaleGen.HeadSkip.Contains("cdlcode") && SaleGen.InvHeadSkip.Contains("csbvcode")
                && SaleGen.AppHeadSkip.Contains("ccode"));
        }

        // 种子行：混合大小写的戳记、业务字段；创建时间被覆盖，其余戳记被删，业务字段不动。
        static void CheckCreate()
        {
            FakeDom dom = new FakeDom();
            dom.Row("DCreateSysTime", Old);
            dom.Row("dModifySysTime", Old);
            dom.Row("DVERIFYSYSTIME", Old);
            dom.Row("dArverifysystime", Old);
            dom.Row("dhclosesystime", Old);
            dom.Row("DCLOSESYSTIME", Old);
            dom.Row("DModDate", "2026-09-29");
            dom.Row("CModifier", "op001");
            dom.Row("cmemo", "文本A");
            dom.Row("ddate", "2026-09-29");
            dom.Row("cverifier", "op001");
            dom.Schema("dcreatesystime", "cmemo", "ddate");
            Expect("create applied", SaStamp.ApplyCreate(dom));
            string[] gone = new string[] {
                "dcreatesystime", "dmodifysystime", "dverifysystime", "dArverifysystime", "dhclosesystime", "dclosesystime", "dmoddate", "cmodifier"
            };
            for (int i = 0; i < gone.Length; i++)
            {
                Expect("create drops " + gone[i], dom.Value(gone[i]) == null);
            }
            Expect("create business", dom.Value("cmemo") == "文本A" && dom.Value("ddate") == "2026-09-29"
                && dom.Value("cverifier") == "op001");
        }

        // 创建时间只在 schema 里或两处都没有：不加列、不读时钟，其余戳记照样删。
        static void CheckCreateSupport()
        {
            FakeDom schemaOnly = new FakeDom();
            schemaOnly.Schema("dCreateSysTime");
            schemaOnly.Row("DVerifySysTime", Old);
            clockReads = 0;
            Expect("create schema only", !SaStamp.ApplyCreate(schemaOnly) && schemaOnly.Value("dcreatesystime") == null
                && schemaOnly.Value("dverifysystime") == null);
            FakeDom none = new FakeDom();
            none.Row("cmemo", "文本A");
            Expect("create missing", !SaStamp.ApplyCreate(none) && none.Value("cmemo") == "文本A");
            Expect("create no clock", clockReads == 0);
        }

        // 修改：修改时间写成 now，创建时间与其它戳记、业务字段不动；行上 / schema 里 / 都没有（force 与否）。
        static void CheckModify()
        {
            FakeDom dom = new FakeDom();
            dom.Row("DCreateSysTime", Old);
            dom.Row("DModifySysTime", Old);
            dom.Row("DVerifySysTime", Old);
            dom.Row("cmemo", "文本A");
            Expect("modify applied", SaStamp.ApplyModify(dom, Clock, false));
            Expect("modify value", dom.Value("dmodifysystime") == Now && dom.Has("DModifySysTime"));
            Expect("modify keeps", dom.Value("dcreatesystime") == Old && dom.Value("dverifysystime") == Old
                && dom.Value("cmemo") == "文本A");
            FakeDom rowOnly = new FakeDom();
            rowOnly.Row("dmodifysystime", Old);
            Expect("modify row only", SaStamp.ApplyModify(rowOnly, Clock, false) && rowOnly.Value("dmodifysystime") == Now);
            FakeDom schemaOnly = new FakeDom();
            schemaOnly.Schema("dModifySysTime");
            Expect("modify schema only", SaStamp.ApplyModify(schemaOnly, Clock, false) && schemaOnly.Has("dModifySysTime"));
            CheckModifyMissing();
        }

        // 修改：行上、schema 里都没有修改时间列时不读时钟、不写；force 时按标准列名写一次。
        static void CheckModifyMissing()
        {
            FakeDom none = new FakeDom();
            none.Row("DCreateSysTime", Old);
            clockReads = 0;
            Expect("modify missing skip", !SaStamp.ApplyModify(none, Clock, false) && none.Value("dmodifysystime") == null
                && none.Value("dcreatesystime") == Old);
            Expect("modify missing no clock", clockReads == 0);
            Expect("modify missing force", SaStamp.ApplyModify(none, Clock, true) && none.Has("dmodifysystime")
                && none.Value("dmodifysystime") == Now && none.Value("dcreatesystime") == Old);
            Expect("modify force one clock read", clockReads == 1);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }

        // 内存里的表头：行属性（保留大小写）与 schema 列名。
        sealed class FakeDom : IStampDom
        {
            readonly List<string[]> row = new List<string[]>();
            readonly List<string> schema = new List<string>();

            internal void Row(string name, string value)
            {
                row.Add(new string[] { name, value });
            }

            internal void Schema(params string[] names)
            {
                schema.AddRange(names);
            }

            // 不分大小写取值，没有为 null。
            internal string Value(string name)
            {
                string actual = RowAttr(name);
                return actual == null ? null : row[IndexOf(actual)][1];
            }

            internal int Count(string name)
            {
                int n = 0;
                for (int i = 0; i < row.Count; i++)
                {
                    if (string.Equals(row[i][0], name, StringComparison.OrdinalIgnoreCase))
                    {
                        n++;
                    }
                }
                return n;
            }

            // 行上有恰为该写法（区分大小写）的属性。
            internal bool Has(string exact)
            {
                return IndexOf(exact) >= 0;
            }

            int IndexOf(string exact)
            {
                for (int i = 0; i < row.Count; i++)
                {
                    if (string.Equals(row[i][0], exact, StringComparison.Ordinal))
                    {
                        return i;
                    }
                }
                return -1;
            }

            public string RowAttr(string name)
            {
                for (int i = 0; i < row.Count; i++)
                {
                    if (string.Equals(row[i][0], name, StringComparison.OrdinalIgnoreCase))
                    {
                        return row[i][0];
                    }
                }
                return null;
            }

            public string SchemaName(string name)
            {
                for (int i = 0; i < schema.Count; i++)
                {
                    if (string.Equals(schema[i], name, StringComparison.OrdinalIgnoreCase))
                    {
                        return schema[i];
                    }
                }
                return null;
            }

            public void Put(string actual, string value)
            {
                int at = IndexOf(actual);
                if (at >= 0)
                {
                    row[at][1] = value;
                    return;
                }
                row.Add(new string[] { actual, value });
            }

            public void Drop(string actual)
            {
                int at = IndexOf(actual);
                if (at >= 0)
                {
                    row.RemoveAt(at);
                }
            }
        }
    }
}
