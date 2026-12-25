using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace U8Co
{
    // 兼容性自检离线自检（续）：清单键的规则、补丁条目、库结构条目的格式、文件读写形状、compat/status 请求体。
    // 只调纯函数，不读注册表和 U8 目录、不连库。由 CompatSelfTest.Run 调用。
    internal static class CompatSelfTestMore
    {
        public static void Run()
        {
            CheckSignatureKeys();
            CheckPatches();
            CheckDbFormat();
            CheckFlat();
            CheckJson();
            CheckDeclared();
            CheckStatusBody();
            CheckWiring();
        }

        static void CheckSignatureKeys()
        {
            List<SigEntry> entries = new List<SigEntry>();
            entries.Add(Entry("qm", "P.A", "Save", "call 1", "ok"));
            entries.Add(Entry("qm", "P.A", "Save", "call 2", "mismatch"));
            entries.Add(Entry("qm", "P.A", "Save", "call 2", "ok"));
            entries.Add(Entry("ado", "ADODB.Command", "", "create 0", "missing"));
            SortedDictionary<string, object> items = CompatSections.SignatureItems(entries);
            True("sig keys", items.Count == 4 && (string)items["qm|P.A|Save"] == "ok"
                && (string)items["qm|P.A|Save|call 2"] == "mismatch" && (string)items["qm|P.A|Save|call 2#2"] == "ok"
                && (string)items["ado|ADODB.Command|"] == "missing");
            CompatScope sig = CompatSections.FromSignatures(entries);
            True("sig absolute", new CompatWatch("signatures", null, sig, new string[0]).Run().Changes.Count == 2
                && new CompatWatch("signatures", sig, sig, new string[0]).Run().Changes.Count == 2);
        }

        static void CheckPatches()
        {
            string[] vendors = new string[] { "用友", "yonyou" };
            True("patch match publisher", CompatPatches.Relevant(vendors, CompatPatches.Row("U8 补丁", "YonYou Network", "1", "")));
            True("patch match name", CompatPatches.Relevant(vendors, CompatPatches.Row("用友U8+ 补丁 DEMO-001", "", "1", "")));
            True("patch no match", !CompatPatches.Relevant(vendors, CompatPatches.Row("Editor", "Other Inc", "1", ""))
                && !CompatPatches.Relevant(vendors, null) && !CompatPatches.Relevant(new string[0], null));
        }

        static void CheckDbFormat()
        {
            Same("kind U", "table", CompatDbProbe.KindName("U "));
            Same("kind V", "view", CompatDbProbe.KindName("V"));
            Same("kind P", "proc", CompatDbProbe.KindName("P"));
            Same("kind TF", "function", CompatDbProbe.KindName("TF"));
            True("kind other", CompatDbProbe.KindName("TR") == null);
            Same("param", "@cAcc nvarchar(6,0,0)", CompatDbProbe.ParamText("@cAcc", "nvarchar(6,0,0)"));
            Same("param return", "(return) int(4,10,0)", CompatDbProbe.ParamText("", "int(4,10,0)"));
            Same("body encrypted", "encrypted 2026-01-01 00:00:00.000", CompatDbProbe.BodyText(Row("enc", "1", "mod",
                "2026-01-01 00:00:00.000")));
            True("body hidden", CompatDbProbe.BodyText(Row("enc", null, "mod", "2026-01-01 00:00:00.000")) == null);
            string hash = Crypto.Hex(Crypto.Sha256(Encoding.UTF8.GetBytes("SELECT 1\nFROM T")));
            Same("body hash", hash, CompatDbProbe.BodyText(Row("def", "SELECT 1\nFROM T")));
            Same("body newline", hash, CompatDbProbe.BodyText(Row("def", "\r\n SELECT 1\r\nFROM T  \r\n")));
            Same("body newline cr", hash, CompatDbProbe.BodyText(Row("def", "SELECT 1\rFROM T")));
            True("body inner blank", hash != CompatDbProbe.BodyText(Row("def", "SELECT 1\n FROM T")));
            True("sql prefix", CompatDbProbe.Sql(CompatDbSql.Objects, "UFSystem.").Contains("FROM UFSystem.sys.objects o")
                && CompatDbProbe.Sql(CompatDbSql.Objects, "").Contains("FROM sys.objects o"));
            True("sql read only", ReadOnly(CompatDbSql.Columns) && ReadOnly(CompatDbSql.Params) && ReadOnly(CompatDbSql.Bodies)
                && ReadOnly(CompatDbSql.Objects) && ReadOnly(CompatDbSql.ObjectsLike) && ReadOnly(CompatDbSql.Deps)
                && ReadOnly(CompatDbSql.Triggers));
        }

        static void CheckFlat()
        {
            CompatScope db = CompatSelfTest.Scope("UFDATA_801_2024", CompatSelfTest.DbItems("T1", "table", "T1.a", "x",
                "P1", "proc", "P1(params)", "", "P1#body", "encrypted"));
            True("objects count", CompatView.Count(db) == 2 && db.Size == 5 && CompatView.Count(CompatScope.Failed("X", "x")) == 0);
            Dictionary<string, object> flat = CompatView.Flat(db.Items);
            True("objects flat", flat.Count == 5 && (string)flat["T1"] == "table" && (string)flat["T1.a"] == "x"
                && (string)flat["P1(params)"] == "" && flat.ContainsKey("P1#body"));
        }

        static Dictionary<string, object> Row(params string[] pairs)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                row[pairs[i]] = pairs[i + 1];
            }
            return row;
        }

        static bool ReadOnly(string sql)
        {
            string upper = sql.ToUpperInvariant();
            return upper.StartsWith("SELECT ") && upper.IndexOf("INSERT", StringComparison.Ordinal) < 0
                && upper.IndexOf("UPDATE", StringComparison.Ordinal) < 0 && upper.IndexOf("DELETE", StringComparison.Ordinal) < 0
                && upper.IndexOf("STRING_SPLIT", StringComparison.Ordinal) < 0 && upper.IndexOf("OPENJSON", StringComparison.Ordinal) < 0;
        }

        static void CheckJson()
        {
            CompatInventory inv = new CompatInventory();
            inv.Id = "b1";
            inv.CheckedAt = "2026-01-02T03:04:05Z";
            inv.AcceptedAt = "2026-01-03T00:00:00Z";
            inv.Note = "文本A";
            inv.BridgeVersion = AppInfo.Version;
            SortedDictionary<string, object> files = CompatScope.NewItems();
            Dictionary<string, object> facts = new Dictionary<string, object>();
            facts["size"] = 12L;
            facts["sha256"] = "00";
            files["CustomerXmlRs.xml"] = facts;
            inv.Sections["eai"] = CompatSelfTest.Scope("eai", files);
            CompatScope db = CompatScope.Failed("UFDATA_801_2024", "缺少 VIEW DEFINITION 权限");
            db.Acc = "801";
            db.Year = 2024;
            inv.Databases["UFDATA_801_2024"] = db;
            string text = CompatJson.Serialize(inv, true);
            string error;
            string note;
            CompatInventory back = CompatJson.Parse(text, true, false, out error, out note);
            True("json sections", CompatSelfTest.Diff("eai", back.Sections["eai"].Items, files).Count == 0);
            CompatScope dbBack = back.Databases["ufdata_801_2024"];
            True("json db", dbBack.Items == null && dbBack.Year == 2024 && dbBack.Acc == "801" && dbBack.Error == db.Error);
            True("json baseline", back.Id == "b1" && back.AcceptedAt == inv.AcceptedAt && back.Note == "文本A"
                && back.BridgeVersion == AppInfo.Version);
            True("json no secrets", text.IndexOf("conn", StringComparison.OrdinalIgnoreCase) < 0);
            string dbHead = "\"UFDATA_801_2024\":{\"acc\":\"801\",\"items\":{}";
            BadJson("json no watched", "", dbHead + "}");
            BadJson("json bad watched", "", dbHead + ",\"watched\":[1]}");
            BadJson("json bad items", "\"eai\":{\"items\":[1]}", "");
            BadJson("json bad value", "\"eai\":{\"items\":{\"a\":1}}", "");
            BadJson("json bad scope", "", "\"x\":3");
            BadJson("json bad scope time", "\"eai\":{\"checked_at\":\"yesterday\",\"items\":{}}", "");
            BadJson("json bad year", "", dbHead + ",\"watched\":[],\"year\":\"2024\"}");
            CompatSelfTest.BadState("json no format", "{\"sections\":{}}");
            CompatSelfTest.BadState("json no recorded", "{\"format\":2,\"sections\":{}}");
            CompatSelfTest.BadState("json bad time", CompatSelfTest.StateText("", "").Replace("\"format\"",
                "\"checked_at\":\"2026-01-02 03:04:05\",\"format\""));
            True("local date", CompatTime.LocalDate("2026-01-02T03:04:05Z") != DateTime.MinValue
                && CompatTime.LocalDate("bad") == DateTime.MinValue && CompatTime.LocalDate(null) == DateTime.MinValue);
        }

        static void BadJson(string name, string sections, string databases)
        {
            CompatSelfTest.BadState(name, CompatSelfTest.StateText(sections, databases));
        }

        // 登记的程序集与报文文件：不重复、扩展名正确；RsXml 名单来自档案表，按不区分大小写排序。
        static void CheckDeclared()
        {
            HashSet<string> files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < CompatAssemblies.Declared.Length; i++)
            {
                CompatAsm a = CompatAssemblies.Declared[i];
                True("asm unique " + a.File, files.Add(a.File) && a.File.EndsWith(".dll", StringComparison.Ordinal)
                    && a.Dirs.Length > 0);
            }
            List<string> rs = CompatAssemblies.RsFiles();
            True("rs files", rs.Count > 10 && rs.Contains("CustomerXmlRs.xml"));
            for (int i = 1; i < rs.Count; i++)
            {
                True("rs sorted " + rs[i], StringComparer.OrdinalIgnoreCase.Compare(rs[i - 1], rs[i]) < 0);
            }
            Same("names", "signatures,components,assemblies,eai,patches", string.Join(",", CompatSections.Names));
            True("server file rooted", Path.IsPathRooted(CompatSections.ServerFile("x.dll")));
            Same("server file args", @"C:\U8SOFT\x.exe", CompatSections.ServerFile(@"C:\U8SOFT\x.exe /automation"));
        }

        static void CheckStatusBody()
        {
            True("status empty", !CompatRoute.ParseStatus(null) && !CompatRoute.ParseStatus(Encoding.UTF8.GetBytes("{}")));
            True("status detail", CompatRoute.ParseStatus(Encoding.UTF8.GetBytes("{\"detail\":true}")));
            BadStatus("status unknown field", "{\"acc\":\"801\"}");
            BadStatus("status detail type", "{\"detail\":\"yes\"}");
            // compat/check 的预算：60 秒，且不晚于 HTTP 等待的截止时刻减 3 秒。
            DateTime now = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            WorkItem item = new WorkItem();
            True("budget default", CompatRoute.Deadline(item, now) == now.AddSeconds(60) && CompatRoute.Deadline(null, now) == now.AddSeconds(60));
            item.DeadlineUtcTicks = now.AddSeconds(50).Ticks;
            True("budget http", CompatRoute.Deadline(item, now) == now.AddSeconds(47));
            item.DeadlineUtcTicks = now.AddSeconds(75).Ticks;
            True("budget ceiling", CompatRoute.Deadline(item, now) == now.AddSeconds(60));
        }

        // compat/check 是读路由：权限规则只要登录（主管在处理函数里判断）、读线程池、不持写闸门、在 Dispatch 路由表里；
        // compat/status 不在路由表里（HTTP 线程上直接返回）。
        static void CheckWiring()
        {
            WorkItem item = new WorkItem();
            item.Path = CompatRoute.CheckPath;
            PermRule rule = PermRegistry.Find(item);
            List<string> routes = DispatchRoutes.Paths();
            True("wiring read", PermRegistry.IsRead(item.Path) && !PermRegistry.PerItem(item.Path) && !WriteGate.IsWrite(item));
            True("wiring rule", rule != null && rule.Auths.Length == 0 && rule.Objs.Length == 0);
            True("wiring sql read", RouteClass.IsSqlRead(item));
            True("wiring routed", routes.Contains(CompatRoute.CheckPath) && !routes.Contains(CompatRoute.StatusPath));
        }

        static void BadStatus(string name, string json)
        {
            try
            {
                CompatRoute.ParseStatus(Encoding.UTF8.GetBytes(json));
            }
            catch (BridgeException ex)
            {
                True(name + " 400", ex.Status == 400);
                return;
            }
            throw new InvalidOperationException("compat " + name);
        }

        static SigEntry Entry(string feature, string progId, string member, string invoke, string status)
        {
            SigNeed need = new SigNeed();
            need.Feature = feature;
            need.ProgId = progId;
            need.Member = member;
            need.Invoke = invoke;
            need.Routes = "*";
            SigEntry e = new SigEntry();
            e.Need = need;
            e.Status = status;
            return e;
        }

        static void True(string name, bool ok)
        {
            CompatSelfTest.True(name, ok);
        }

        static void Same(string name, string want, string got)
        {
            CompatSelfTest.Same(name, want, got);
        }
    }
}
