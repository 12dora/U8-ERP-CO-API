using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest：写入操作目录的解析与校验（WriteOperations），请求 → 操作 id 的共用向量（WriteOperationIds）。
    // 向量 res/write-operation-vectors.json、冻结的判定表 res/write-operation-decisions.json 与 co/client/tests/fixtures 下的同名文件
    // 内容相同（co/e2e/tests/test_write_operation_copies.py 核对）。不连库、不建 COM。
    internal static class WriteOperationsSelfTest
    {
        const string Vectors = "res/write-operation-vectors.json";
        const string Decisions = "res/write-operation-decisions.json";

        public static void Run()
        {
            WriteOperations.Load();
            CheckOpenable();
            CheckBadCatalog();
            CheckVectors();
            CheckRoutes();
        }

        internal static Dictionary<string, object> VectorFile()
        {
            return Read(Vectors);
        }

        internal static Dictionary<string, object> DecisionFile()
        {
            return Read(Decisions);
        }

        // 判定表的请求：向量文件的前 vectors 条，再接判定表自己的 requests。
        internal static List<Dictionary<string, object>> FrozenRequests()
        {
            Dictionary<string, object> decisions = DecisionFile();
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            object[] vectors = (object[])VectorFile()["vectors"];
            for (int i = 0; i < (int)decisions["vectors"]; i++)
            {
                list.Add((Dictionary<string, object>)vectors[i]);
            }
            foreach (object one in (object[])decisions["requests"])
            {
                list.Add((Dictionary<string, object>)one);
            }
            return list;
        }

        static Dictionary<string, object> Read(string name)
        {
            return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(EmbeddedText.Read(name));
        }

        static void CheckOpenable()
        {
            Expect("u8 with case", WriteOperations.Openable("vouchers/create:sale_order"));
            Expect("kept", WriteOperations.Openable("vouchers/head_fix:dispatch"));
            Expect("sql", WriteOperations.ClosedReason("gl/vouchers/unpost").Contains("SQL"));
            Expect("no case", WriteOperations.ClosedReason("vouchers/position_clear:sale_out").Contains("用例"));
            Expect("unknown", WriteOperations.ClosedReason("vouchers/create:?").Contains("没有这个编号")
                && WriteOperations.ClosedReason(null) != null && !WriteOperations.Listed("vouchers/create"));
            Expect("no parts", WriteOperations.PartsOf("vouchers/load") == null && WriteOperations.PartsOf(null) == null);
        }

        static void CheckBadCatalog()
        {
            const string head = "{\"version\":1,\"operations\":[";
            const string row = "{\"id\":\"a/b:c\",\"by\":\"u8\",\"cases\":[]}";
            WriteOperations.Book book = WriteOperations.Parse(head + row + "]}");
            Expect("catalog ok", book.Rows.Count == 1 && book.Routes["a/b"].Kinds.Contains("c"));
            string[] broken = new string[]
            {
                "{}", "{\"version\":2,\"operations\":[" + row + "]}", head + "]}", head + row + "," + row + "]}", head + "1]}",
                head + "{\"id\":\"\",\"by\":\"u8\",\"cases\":[]}]}", head + "{\"id\":\"a:b:c\",\"by\":\"u8\",\"cases\":[]}]}",
                head + "{\"id\":\"a\",\"by\":\"x\",\"cases\":[]}]}", head + "{\"id\":\"a\",\"by\":\"u8\"}]}",
                head + "{\"id\":\"a\",\"by\":\"u8\",\"cases\":[1]}]}", head + "{\"id\":\"a\",\"by\":\"u8\",\"cases\":[],\"kept\":false}]}",
                head + "{\"id\":\"a\",\"by\":\"u8\",\"cases\":[],\"open\":true}]}"
            };
            for (int i = 0; i < broken.Length; i++)
            {
                Expect("catalog broken " + i.ToString(), Refused(broken[i]));
            }
        }

        static bool Refused(string json)
        {
            try
            {
                WriteOperations.Parse(json);
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }

        static void CheckVectors()
        {
            List<object> all = new List<object>((object[])VectorFile()["vectors"]);
            all.AddRange((object[])DecisionFile()["requests"]);
            int checkedCount = 0;
            foreach (object raw in all)
            {
                Dictionary<string, object> one = (Dictionary<string, object>)raw;
                object wanted;
                if (!one.TryGetValue("ids", out wanted))
                {
                    continue;
                }
                checkedCount++;
                string[] got = WriteOperationIds.Of("/u8co/v1/" + (string)one["route"], (Dictionary<string, object>)one["body"]);
                HashSet<string> want = new HashSet<string>(StringComparer.Ordinal);
                foreach (object id in (object[])wanted)
                {
                    want.Add((string)id);
                }
                Expect("vector " + new JavaScriptSerializer().Serialize(one) + " = " + string.Join(" ", got),
                    want.SetEquals(got) && want.Count == got.Length);
            }
            Expect("vector count", checkedCount >= 248);
        }

        // 每条写路由都在目录里（组合写入按步骤判定）；目录外的路径、空请求体都得到不能放行的 id。
        static void CheckRoutes()
        {
            foreach (string path in WriteClass.Paths())
            {
                string[] ids = WriteOperationIds.Of(path, new Dictionary<string, object>());
                Expect("route listed " + path, ids.Length == 1 && (WriteOperations.Listed(ids[0]) || WriteOperations.PartsOf(RouteOf(ids[0])) != null));
            }
            Expect("unknown route", WriteOperationIds.Of("/u8co/v1/vouchers/load", null)[0] == "vouchers/load:?"
                && !WriteOperations.Openable(WriteOperationIds.Of(null, null)[0]));
        }

        static string RouteOf(string id)
        {
            return id.Split('#', ':')[0];
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("write operations " + name);
            }
        }
    }
}
