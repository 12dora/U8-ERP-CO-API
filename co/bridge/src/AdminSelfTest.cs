using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 管理命令的纯逻辑：命令行、运行前提、主机探测判定、名单改写、脱敏、ZIP、错误行。
    internal static class AdminSelfTest
    {
        public static void Run()
        {
            Args();
            Requirements();
            Probe();
            Access();
            Splice();
            LogRedaction();
            FreeText();
            Structured();
            Zip();
            Errors();
            // 签名检查的结论、健康检查的 auth、按计算机汇总的连接情况（PeersSelfTest）。
            PeersSelfTest.Run();
            // 账套名称缓存与 --accounts（AccountNamesSelfTest）。
            AccountNamesSelfTest.Run();
            // 主机探测里的 U8 版本、目录说明和签名问题清单。
            ProbeU8SelfTest.Run();
            // 兼容报告的字段取舍和大小上限。
            CompatReportSelfTest.Run();
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("admin " + name);
            }
        }

        static string Refused(Action act)
        {
            try
            {
                act();
                return "";
            }
            catch (AdminRefusal ex)
            {
                return ex.Code;
            }
        }

        static Dictionary<string, object> Obj(string json)
        {
            return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
        }

        static BridgeArgs Parse(string line)
        {
            return BridgeArgs.Parse(line.Split(' '));
        }

        static void Args()
        {
            BridgeArgs args = Parse("--login-check --root C:\\x\\y --acc 801 --year 2026 --operator op001 --json");
            Expect("args login", args != null && args.Json && args.Value("--acc") == "801" && args.Value("--date") == null);
            Expect("args diagnose", Parse("--diagnose --root C:\\x\\y --out C:\\x\\d.zip") != null);
            Expect("args foreign value", Parse("--errors --acc 801") == null);
            Expect("args check config json", Parse("--check-config --root C:\\x\\y --json") != null);
            Expect("args foreign json", Parse("--console --json") == null);
            Expect("check config failed", SigReport.AsciiJson(ConfigCheckCli.Failed("缺少 a"))
                == "{\"ok\":false,\"code\":\"config_invalid\",\"message\":\"\\u7f3a\\u5c11 a\"}");
            Expect("check config passed", SigReport.AsciiJson(ConfigCheckCli.Passed(new string[0])) == "{\"ok\":true,\"warnings\":[]}");
            Expect("args repeated", Parse("--errors --last 1 --last 2") == null);
            Expect("admin list", AdminCli.NeedsAdmin("--set-access") && AdminCli.NeedsAdmin("--diagnose")
                && AdminCli.NeedsAdmin("--login-check") && !AdminCli.NeedsAdmin("--probe-host"));
            byte[] key = Crypto.EncKey(Crypto.ParseHexLower(SelfTest.SecretHex));
            Expect("encrypt", Crypto.Decrypt(key, Crypto.Encrypt(key, "口令 a1")) == "口令 a1");
            Expect("stdin line", LoginCheckCli.FirstLine(" p w \r\nx") == " p w ");
        }

        static void Requirements()
        {
            Expect("dotnet ok", HostRequirements.DotNetProblem(528040) == null);
            string low = HostRequirements.DotNetProblem(461808);
            Expect("dotnet low", low != null && low.Contains(HostRequirements.Net48Page) && low.Contains("重启"));
            Expect("shell", HostRequirements.PowerShellProblem("5.1.17763.1") == null
                && HostRequirements.PowerShellProblem("4.0") != null && HostRequirements.PowerShellProblem(null) != null);
        }

        static HostFacts Host(int major, int minor, int build)
        {
            HostFacts facts = new HostFacts();
            facts.Major = major;
            facts.Minor = minor;
            facts.Build = build;
            facts.Os64 = true;
            facts.DotNetRelease = 533320;
            facts.PowerShell = "5.1.1";
            facts.U8Home = @"C:\U8SOFT";
            facts.LoginFileVersion = "18.0.0.1";
            facts.U8Server = "APPHOST";
            facts.U8AppService = "running";
            facts.LicenseServer = "APPHOST";
            facts.Products.Add(new Dictionary<string, object>());
            facts.Signatures = new Dictionary<string, object>();
            facts.Signatures["summary"] = "ok";
            facts.Port = ProbeHost.DefaultPort;
            return facts;
        }

        static void Probe()
        {
            AdminResult good = ProbeJudge.Result(Host(10, 0, 17763));
            Expect("probe ok", good.Exit == 0 && (string)good.Body["state"] == "ok" && (bool)good.Body["api_service"]);
            AdminResult old = ProbeJudge.Result(Host(6, 3, 9600));
            Expect("probe 2012r2", old.Exit == 0 && (string)old.Body["state"] == "ok" && (bool)old.Body["api_service"]);
            Expect("probe 2012", !ProbeJudge.ApiService(Host(6, 2, 9200)));
            AdminResult bad = ProbeJudge.Result(Host(6, 1, 7601));
            Expect("probe 2008r2", bad.Exit == 2 && !(bool)bad.Body["ok"]);
            HashSet<int> used = new HashSet<int>(new int[] { 18089, 18090 });
            Expect("free port", ProbeHost.FreePort(used, 18089) == 18091);
            string image = "\"C:\\a b\\bin\\u8co-bridge.exe\" --root \"C:\\运行 目录\\u8co\" --service-name u8co";
            Expect("bridge root", ProbeHost.BridgeRoot(image, "d") == @"C:\运行 目录\u8co"
                && ProbeHost.BridgeRoot(@"C:\a\u8co-bridge.exe", "d") == "d" && ProbeHost.BridgeRoot(@"C:\a\x.exe", "d") == null);
            Expect("prefix port", ProbeHost.PortOf("http://+:18089/u8co/") == 18089 && ProbeHost.PortOf("x") == 0);
            Expect("health url", Diagnose.HealthUrl("http://+:8/u8co/") == "http://127.0.0.1:8/u8co/v1/health"
                && Diagnose.HealthUrl("http://198.51.100.7:9/u8co/") == "http://198.51.100.7:9/u8co/v1/health");
        }

        static void Access()
        {
            Dictionary<string, object> current = Obj("{\"allowedAccounts\":[\"801\",\"802\"],\"readOnlyAccounts\":[\"802\"]}");
            AccessChange keep = AccessChange.Plan(current, Obj("{\"clients\":[\"203.0.113.5\"]}"));
            Expect("access keep", keep.Unconfirmed.Count == 0 && keep.Edits().Count == 1 && keep.Edits()[0].Key == "allowedClients");
            AccessChange open = AccessChange.Plan(current, Obj("{\"read_only_accounts\":[]}"));
            Expect("access unconfirmed", open.Unconfirmed.Count == 1 && open.Unconfirmed[0] == "802");
            AccessChange said = AccessChange.Plan(current, Obj("{\"read_only_accounts\":[],\"make_writable\":[\"802\"]}"));
            Expect("access confirmed", said.Unconfirmed.Count == 0);
            AccessChange gone = AccessChange.Plan(current, Obj("{\"accounts\":[\"801\"],\"read_only_accounts\":[]}"));
            Expect("access removed", gone.Unconfirmed.Count == 0);
            Expect("access permission kept", keep.OldPermission == "off" && keep.NewPermission == "off");
            AccessChange perm = AccessChange.Plan(current, Obj("{\"write_permission\":\"enforce\"}"));
            Expect("access permission", perm.Edits().Count == 1 && perm.Edits()[0].Key == "writePermission" && perm.Edits()[0].Value == "\"enforce\"");
            Expect("access permission value", Refused(delegate { AccessChange.Plan(current, Obj("{\"write_permission\":\"on\"}")); }) == "bad_input");
            Expect("access unknown", Refused(delegate { AccessChange.Plan(current, Obj("{\"testAccounts\":[]}")); }) == "bad_input");
            Expect("access type", Refused(delegate { AccessChange.Plan(current, Obj("{\"accounts\":\"801\"}")); }) == "bad_input");
        }

        static string Set(string text, string key, string value)
        {
            List<KeyValuePair<string, string>> edits = new List<KeyValuePair<string, string>>();
            edits.Add(new KeyValuePair<string, string>(key, value));
            return JsonSplice.Set(text, edits);
        }

        static void Splice()
        {
            string text = "{\r\n  \"z\": {\"allowedAccounts\": [1]},\r\n  \"allowedAccounts\": [ \"801\" ],\r\n"
                + "  \"自定义\": 1.50,\r\n  \"q\": \"a}\\\"]\"\r\n}\r\n";
            string changed = Set(text, "allowedAccounts", "[\"802\"]");
            Expect("splice replace", changed == text.Replace("[ \"801\" ]", "[\"802\"]"));
            string added = Set(text, "allowedClients", "[]");
            Expect("splice append", added == text.Replace("\"a}\\\"]\"", "\"a}\\\"]\",\r\n  \"allowedClients\": []"));
            Expect("splice empty", Set("{}", "a", "[]") == "{\"a\": []}");
            bool refused = false;
            try
            {
                Set("{'a':1}", "a", "2");
            }
            catch (FormatException)
            {
                refused = true;
            }
            Expect("splice lenient", refused);
        }

        static void LogRedaction()
        {
            string line = "{\"ts\":\"2026-01-02T03:04:05Z\",\"ip\":\"203.0.113.5\",\"path\":\"/u8co/v1/vouchers/load\",\"acc\":\"801\","
                + "\"operator\":\"op001\",\"id\":7,\"caller\":\"svc\",\"outcome\":\"not_found\",\"message\":\"客户 张三\","
                + "\"detail\":\"SO0001\",\"duration_ms\":12,\"extra\":\"张三\",\"op\":\"张三\"}";
            Dictionary<string, object> kept = Obj(DiagRedact.LogLine(line));
            Expect("log fields", kept.Count == 4 && kept.ContainsKey("ts") && kept.ContainsKey("path")
                && kept.ContainsKey("outcome") && kept.ContainsKey("duration_ms"));
            Expect("log path", !Obj(DiagRedact.LogLine("{\"path\":\"/u8co/v1/801\"}")).ContainsKey("path"));
            Expect("log not object", DiagRedact.LogLine("[1]") == null);
        }

        static void FreeText()
        {
            Dictionary<string, object> config = Obj("{\"u8Server\":\"APPHOST\",\"permEvaluateOperators\":[\"op001\"]}");
            List<string> names = DiagRedact.Names(config, "BOX1");
            string text = DiagRedact.Text("BOX1 连接 apphost 203.0.113.5 fe80::1 账套 801 C:\\a b\\c.txt 'x y' Password=abc op001", names);
            string[] gone = new string[] { "BOX1", "apphost", "203.0", "fe80", "801", "c.txt", "x y", "abc", "op001" };
            Expect("text", Array.TrueForAll(gone, delegate(string part) { return text.IndexOf(part, StringComparison.Ordinal) < 0; }));
            Expect("text value", DiagRedact.Text("编码无效：张三", names) == "编码无效：<值>");
            string[] crash = new string[]
            {
                "2026-01-02T03:04:05Z blocked X.dll",
                "System.InvalidOperationException: 客户 张三",
                "在 客户 张三 的单据上",
                "   在 U8Co.AppHost.Start()",
                "   at U8Co.Program.Main(String[] args)"
            };
            string kept = DiagRedact.Unhandled(crash, names);
            Expect("crash", kept.IndexOf("张三", StringComparison.Ordinal) < 0 && kept.Contains("blocked X.dll")
                && kept.Contains("System.InvalidOperationException\r\n") && kept.Contains("AppHost.Start()") && kept.Contains("Main("));
        }

        static void Structured()
        {
            Dictionary<string, object> config = DiagRedact.Config(Obj("{\"listenPrefix\":\"http://198.51.100.7:8/u8co/\","
                + "\"u8Server\":\"APPHOST\",\"allowedAccounts\":[\"801\",\"802\"],\"staWorkers\":4,\"mystery\":\"张三\"}"));
            Expect("config", (string)config["listenPrefix"] == "http://<主机>:8/u8co/" && (string)config["u8Server"] == "<已设置>"
                && (string)config["allowedAccounts"] == "<2 项>" && (int)config["staWorkers"] == 4 && !config.ContainsKey("mystery"));
            Dictionary<string, object> health = DiagRedact.Health(Obj("{\"ok\":true,\"queued\":0,\"worker_queued\":[0,1],"
                + "\"release\":\"1.2.3+local\",\"read_only_accounts\":[\"801\"],\"license\":{\"station\":\"张三\"},\"new_key\":1}"));
            Expect("health", health.Count == 4 && (string)health["release"] == "1.2.3+local"
                && !health.ContainsKey("read_only_accounts") && !health.ContainsKey("license"));
            object tree = DiagRedact.Tree(Obj("{\"note\":\"张三\",\"a\":[\"APPHOST\",\"18.0.1.2\",\"D:\\\\U8\\\\x.dll\"]}"),
                DiagRedact.Names(null, "APPHOST"));
            Expect("tree", new JavaScriptSerializer().Serialize(tree)
                == "{\"a\":[\"\\u003c名称\\u003e\",\"18.0.1.2\",\"\\u003c路径\\u003e\"]}");
        }

        static void Zip()
        {
            Expect("crc", ZipWriter.Crc32(Encoding.ASCII.GetBytes("123456789")) == 0xCBF43926u);
            byte[] data = Encoding.UTF8.GetBytes("诊断 诊断 诊断");
            List<KeyValuePair<string, byte[]>> entries = new List<KeyValuePair<string, byte[]>>();
            entries.Add(new KeyValuePair<string, byte[]>("a.txt", data));
            byte[] zip = ZipWriter.Build(entries, new DateTime(2026, 1, 2, 3, 4, 6));
            int packed = BitConverter.ToInt32(zip, 18);
            MemoryStream source = new MemoryStream(zip, 30 + 5, packed);
            MemoryStream plain = new MemoryStream();
            using (DeflateStream inflate = new DeflateStream(source, CompressionMode.Decompress))
            {
                inflate.CopyTo(plain);
            }
            Expect("zip entry", BitConverter.ToUInt32(zip, 0) == 0x04034b50u && Convert.ToBase64String(plain.ToArray())
                == Convert.ToBase64String(data) && BitConverter.ToUInt32(zip, zip.Length - 22) == 0x06054b50u);
        }

        static void Errors()
        {
            Dictionary<string, object> row = RecentErrors.Pick("{\"ts\":\"t\",\"path\":\"/u8co/v1/x\",\"outcome\":\"internal\","
                + "\"message\":\"张三\",\"detail\":\"d\",\"id\":3,\"acc\":\"801\"}");
            Expect("error row", row != null && (string)row["acc"] == "801" && !row.ContainsKey("message")
                && !row.ContainsKey("detail") && !row.ContainsKey("id"));
            Expect("error ok", RecentErrors.Pick("{\"path\":\"/p\",\"outcome\":\"ok\"}") == null);
            Expect("error event", RecentErrors.Pick("{\"event\":\"e\",\"outcome\":\"x\"}") == null);
            Expect("error count", RecentErrors.Count("500") == 500
                && Refused(delegate { RecentErrors.Count("501"); }) == "bad_request"
                && Refused(delegate { RecentErrors.Count(null); }) == "bad_request");
            Expect("day file", AuditLogCompression.DayFile("u8co-20260102.log.gz") && !AuditLogCompression.DayFile("x.log"));
        }
    }
}
