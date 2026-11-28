using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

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
            True("sig absolute", CompatSections.FromSignatures(entries).Absolute);
        }

        static void CheckPatches()
        {
            string[] vendors = new string[] { "用友", "yonyou" };
            True("patch match publisher", CompatPatches.Matches(vendors, "YonYou Network", "U8 补丁"));
            True("patch match name", CompatPatches.Matches(vendors, "", "用友U8+ 补丁 DEMO-001"));
            True("patch no match", !CompatPatches.Matches(vendors, "Other Inc", "Editor"));
            List<CompatPatchRow> rows = new List<CompatPatchRow>();
            rows.Add(Row("U8 补丁甲", "1.0", "20260101"));
            rows.Add(Row("U8 补丁甲", "1.0", "20260101"));
            rows.Add(Row("U8 补丁乙", "1.0", "20260101"));
            rows.Add(Row("U8 补丁乙", "2.0", "20260201"));
            SortedDictionary<string, object> items = CompatPatches.Items(rows);
            True("patch keys", items.Count == 3 && items.ContainsKey("U8 补丁甲") && items.ContainsKey("U8 补丁乙|1.0")
                && items.ContainsKey("U8 补丁乙|2.0"));
            Dictionary<string, object> v = (Dictionary<string, object>)items["U8 补丁乙|2.0"];
            True("patch value", v.Count == 2 && (string)v["version"] == "2.0" && (string)v["installed"] == "20260201");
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
            Same("body encrypted", "encrypted", CompatDbProbe.BodyHash(null));
            Same("body hash", Crypto.Hex(Crypto.Sha256(Encoding.UTF8.GetBytes("SELECT 1"))), CompatDbProbe.BodyHash("SELECT 1"));
            True("body len", CompatDbProbe.BodyHash("x").Length == 64);
            True("sql prefix", CompatDbProbe.Sql(CompatDbSql.Objects, "UFSystem.").Contains("FROM UFSystem.sys.objects o")
                && CompatDbProbe.Sql(CompatDbSql.Objects, "").Contains("FROM sys.objects o"));
            True("sql read only", ReadOnly(CompatDbSql.Columns) && ReadOnly(CompatDbSql.Params) && ReadOnly(CompatDbSql.Bodies)
                && ReadOnly(CompatDbSql.Objects));
            SortedDictionary<string, object> items = CompatSelfTest.Items("T1", "table", "T1.a", "x", "P1", "proc",
                "P1(params)", "", "P1#body", "encrypted");
            True("objects count", CompatView.Objects(items) == 2 && CompatView.Objects(null) == 0);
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
            inv.CheckedAt = "2026-01-02T03:04:05Z";
            inv.AcceptedAt = "2026-01-03T00:00:00Z";
            inv.Note = "文本A";
            CompatScope sec = new CompatScope();
            sec.Name = "eai";
            sec.Items = CompatScope.NewItems();
            Dictionary<string, object> facts = new Dictionary<string, object>();
            facts["size"] = 12L;
            facts["sha256"] = "00";
            sec.Items["CustomerXmlRs.xml"] = facts;
            inv.Sections["eai"] = sec;
            CompatScope db = CompatScope.Failed("UFDATA_801_2024", "缺少 VIEW DEFINITION 权限");
            db.Acc = "801";
            db.Year = 2024;
            inv.Databases["UFDATA_801_2024"] = db;
            JavaScriptSerializer ser = new JavaScriptSerializer();
            string text = ser.Serialize(CompatJson.ToMap(inv, true));
            CompatInventory back = CompatJson.FromMap((Dictionary<string, object>)ser.DeserializeObject(text), true);
            True("json sections", CompatDiff.Diff("eai", back.Sections["eai"].Items, sec.Items).Count == 0);
            CompatScope dbBack = back.Databases["ufdata_801_2024"];
            True("json db", dbBack.Items == null && dbBack.Year == 2024 && dbBack.Acc == "801" && dbBack.Error == db.Error);
            True("json baseline", back.AcceptedAt == inv.AcceptedAt && back.Note == "文本A" && back.BridgeVersion == AppInfo.Version);
            True("json no secrets", text.IndexOf("conn", StringComparison.OrdinalIgnoreCase) < 0);
            BadJson("json bad items", "{\"format\":1,\"sections\":{\"eai\":{\"items\":[1]}}}");
            BadJson("json bad value", "{\"format\":1,\"sections\":{\"eai\":{\"items\":{\"a\":1}}}}");
            BadJson("json bad scope", "{\"format\":1,\"sections\":{},\"databases\":{\"x\":3}}");
            BadJson("json no format", "{\"sections\":{}}");
            BadJson("json bad format", "{\"format\":2,\"sections\":{}}");
            BadJson("json bad time", "{\"format\":1,\"sections\":{},\"checked_at\":\"2026-01-02 03:04:05\"}");
            BadJson("json bad scope time", "{\"format\":1,\"sections\":{\"eai\":{\"checked_at\":\"yesterday\",\"items\":{}}}}");
            BadJson("json bad year",
                "{\"format\":1,\"sections\":{},\"databases\":{\"UFDATA_801_2024\":{\"acc\":\"801\",\"year\":\"2024\"}}}");
            True("local date", CompatTime.LocalDate("2026-01-02T03:04:05Z") != DateTime.MinValue
                && CompatTime.LocalDate("bad") == DateTime.MinValue && CompatTime.LocalDate(null) == DateTime.MinValue);
        }

        static void BadJson(string name, string json)
        {
            try
            {
                CompatJson.FromMap(CompatSelfTest.Map(json), false);
            }
            catch (InvalidDataException)
            {
                return;
            }
            throw new InvalidOperationException("compat " + name);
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

        static CompatPatchRow Row(string name, string version, string installed)
        {
            CompatPatchRow row = new CompatPatchRow();
            row.Name = name;
            row.Version = version;
            row.Installed = installed;
            return row;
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
