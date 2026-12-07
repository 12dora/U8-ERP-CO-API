using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的 --dump-meta 部分（MetaDump）：快照非空、每个单据类型有 title 和 ops、test_only_sites 与登记表逐行对应
    // （route 不带前缀）、规范 JSON 的键序与转义、两次生成逐字节相同。不连库、不建 COM。
    internal static class MetaDumpSelfTest
    {
        public static void Run()
        {
            SortedDictionary<string, object> doc = MetaDump.Build();
            string first = MetaDump.Render(doc);
            Expect("meta dump non-empty", first.Length > 1000 && first.EndsWith("}\n", StringComparison.Ordinal) && first.IndexOf('\r') < 0);
            Expect("meta dump identical on two runs", first == MetaDump.Render(MetaDump.Build()));
            Expect("meta dump keys", doc.ContainsKey("kinds") && doc.ContainsKey("archives") && doc.ContainsKey("gl") && doc.ContainsKey("revision"));
            Expect("meta dump no runtime part", !doc.ContainsKey("features") && !doc.ContainsKey("read_only_accounts"));
            CheckKinds(doc["kinds"] as IList);
            CheckSites(doc["test_only_sites"] as IList);
            CheckRender();
        }

        static void CheckKinds(IList kinds)
        {
            Expect("meta dump kinds", kinds != null && kinds.Count > 0);
            foreach (object item in kinds)
            {
                IDictionary kind = item as IDictionary;
                Expect("meta dump kind map", kind != null);
                string title = kind["title"] as string;
                IDictionary ops = kind["ops"] as IDictionary;
                Expect("meta dump kind title " + kind["name"], !string.IsNullOrEmpty(title));
                Expect("meta dump kind ops " + kind["name"], ops != null && ops.Count > 0);
            }
        }

        static void CheckSites(IList sites)
        {
            string[][] table = WriteClassSelfTest.TestOnlySites;
            Expect("meta dump sites count", sites != null && sites.Count == table.Length);
            for (int i = 0; i < table.Length; i++)
            {
                IDictionary row = (IDictionary)sites[i];
                string route = (string)row["route"];
                Expect("meta dump site route " + route, route.Length > 0 && route[0] != '/' && table[i][0].EndsWith(route, StringComparison.Ordinal));
                Expect("meta dump site fields " + route, (string)row["kind"] == table[i][1] && (string)row["text"] == table[i][2]);
            }
        }

        // 键按序数排序、空容器、转义、数字与布尔。
        static void CheckRender()
        {
            SortedDictionary<string, object> map = new SortedDictionary<string, object>(StringComparer.Ordinal);
            map["b"] = new object[] { 1, true, null, "a\"b\\c\n\u0001中" };
            map["a"] = new Dictionary<string, object>();
            map["B"] = new string[0];
            string expect = "{\n \"B\": [],\n \"a\": {},\n \"b\": [\n  1,\n  true,\n  null,\n  \"a\\\"b\\\\c\\n\\u0001中\"\n ]\n}\n";
            Expect("meta dump render", MetaDump.Render(map) == expect);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
