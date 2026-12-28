using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 兼容报告：私有值不进报告、字段取舍、大小上限、命令行。只测纯逻辑。由 AdminSelfTest.Run 调用。
    internal static class CompatReportSelfTest
    {
        // 事实里放进的私有值；报告里一个都不能出现。
        static readonly string[] Private = new string[]
        {
            "PRIVATE-HOST", "私有目录", "zhangsan", "198.51.100.9", "801", "UFDATA", "张三的备注", "口令Secret1",
            "u8co_0123456789abcdef", "private-service", "private-publisher", "王小明定制", "PRIVATE-PRODUCT", "18089"
        };

        public static void Run()
        {
            Args();
            Redacts();
            Fields();
            Versions();
            PatchNames();
            Unreadable();
            Signatures();
            Size();
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("compat report " + name);
            }
        }

        static BridgeArgs Parse(string line)
        {
            return BridgeArgs.Parse(line.Split(' '));
        }

        static void Args()
        {
            BridgeArgs args = Parse("--compat-report --out C:\\x\\r.json --root C:\\x\\y --api-version 0.3.0 --manager-version 0.3.1 --json");
            Expect("args", args != null && args.Json && args.Value(CompatReport.ApiFlag) == "0.3.0"
                && args.Value(CompatReport.ManagerFlag) == "0.3.1");
            Expect("args without root", Parse("--compat-report --out C:\\x\\r.json --u8-home D:\\U8SOFT") != null);
            Expect("args foreign version", Parse("--errors --api-version 0.3.0") == null);
            Expect("args no admin", !AdminCli.NeedsAdmin(CompatReport.Mode) && AdminCli.Owns(CompatReport.Mode));
        }

        static HostFacts Facts()
        {
            HostFacts facts = new HostFacts();
            facts.Major = 10;
            facts.Build = 17763;
            facts.Os64 = true;
            facts.DotNetRelease = 533320;
            facts.PowerShell = "5.1.17763.1";
            facts.U8Home = @"D:\私有目录\U8SOFT";
            facts.HomeProblem = @"D:\home\zhangsan";
            facts.OtherHome = @"E:\私有目录";
            facts.LoginFileVersion = "18.0.0.1";
            facts.U8Server = "PRIVATE-HOST";
            facts.U8AppService = "running";
            facts.LicenseServer = "198.51.100.9";
            facts.Port = 18089;
            HostBridge bridge = new HostBridge();
            bridge.Service = "private-service";
            bridge.Root = @"D:\私有目录\u8co";
            bridge.Port = 18089;
            facts.Bridges.Add(bridge);
            Product(facts, "U8ERP-SA", "12.0.0.0", "20240101");
            Product(facts, "CP-U8V18.0-100000-241008-EXEC", "12.0.0.0", "PRIVATE-HOST");
            Product(facts, "KB-U8V18.0-000002-123456-InterfaceChangeFiles", "口令Secret1", "20240102");
            Product(facts, "U8ERP-SA 王小明定制", "12.0.0.0", "20240101");
            Product(facts, "PRIVATE-PRODUCT", "1.0", "20240101");
            Product(facts, "U8ERP-PRIVATE-HOST", "12.0.0.0", "20240101");
            Product(facts, "U8ERP-SCM-ST", "198.51.100.9", "20240101");
            facts.Signatures = new Dictionary<string, object>();
            facts.Signatures["summary"] = "mismatch:1";
            facts.SigEntries = Entries();
            return facts;
        }

        static void Product(HostFacts facts, string name, string version, string installed)
        {
            facts.Products.Add(CompatPatches.Row(name, "private-publisher", version, installed));
        }

        static SigEntry Entry(string feature, string member, string status, string detail)
        {
            SigEntry entry = new SigEntry();
            entry.Need = new SigNeed();
            entry.Need.Feature = feature;
            entry.Need.Routes = "/u8co/v1/vouchers/load";
            entry.Need.ProgId = "Demo.Class";
            entry.Need.Member = member;
            entry.Need.Invoke = "method";
            entry.Need.ArgCount = 2;
            SigJudge.Set(entry, status, detail);
            return entry;
        }

        static List<SigEntry> Entries()
        {
            List<SigEntry> entries = new List<SigEntry>();
            entries.Add(Entry("sa", "Init", "ok", ""));
            entries.Add(Entry("sa", "Save", "mismatch", "类型库里没有成员 Save"));
            entries.Add(Entry("pu", "", "missing", "ProgID 未注册"));
            entries.Add(Entry("st", "Load", "ok", ""));
            return entries;
        }

        // compat/status 响应体：备注、账套库、差异内容和出错说明都带私有值。
        static Dictionary<string, object> Status()
        {
            string json = "{\"ok\":true,\"summary\":\"drift\",\"baseline\":{\"note\":\"张三的备注\"},"
                + "\"sections\":[{\"name\":\"patches\",\"status\":\"drift\",\"items\":3,\"changes\":1,\"error\":\"PRIVATE-HOST\"},"
                + "{\"name\":\"private-service\",\"status\":\"ok\",\"items\":1,\"changes\":0},"
                + "{\"name\":\"eai\",\"status\":\"PRIVATE-HOST\",\"items\":1,\"changes\":0}],"
                + "\"databases\":[{\"key\":\"UFDATA_801_2026\",\"acc\":\"801\"}],"
                + "\"changes\":[{\"before\":{\"path\":\"D:\\\\私有目录\"}}],\"key\":\"u8co_0123456789abcdef\"}";
            Dictionary<string, object> map = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
            map["sections"] = new List<object>((object[])map["sections"]);
            return map;
        }

        static CompatReportInput Input()
        {
            CompatReportInput input = new CompatReportInput();
            input.Host = Facts();
            input.Compat = Status();
            input.BridgeVersion = "0.3.0";
            input.ApiVersion = "0.3.0+zhangsan";
            input.ManagerVersion = @"D:\home\zhangsan";
            input.GeneratedUtc = new DateTime(2026, 1, 15, 2, 45, 0, DateTimeKind.Utc);
            return input;
        }

        static Dictionary<string, object> Read(string text)
        {
            return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
        }

        static Dictionary<string, object> Map(object value)
        {
            return (Dictionary<string, object>)value;
        }

        static void Redacts()
        {
            string text = CompatReport.Render(Input());
            foreach (string value in Private)
            {
                Expect("private " + value, text.IndexOf(value, StringComparison.OrdinalIgnoreCase) < 0);
            }
            CompatReportInput none = Input();
            none.Host.U8Home = null;
            none.Host.SigEntries = null;
            none.Compat = null;
            Dictionary<string, object> body = Read(CompatReport.Render(none));
            Expect("no home", !(bool)Map(body["u8"])["home_found"] && Map(body["u8"])["version"] == null);
            Expect("no signatures", (string)Map(body["signatures"])["summary"] == "unknown" && !body.ContainsKey("compat_sections"));
        }

        static void Fields()
        {
            Dictionary<string, object> body = Read(CompatReport.Render(Input()));
            Expect("format", (string)body["format"] == CompatReport.Format);
            Dictionary<string, object> programs = Map(body["programs"]);
            Expect("programs", (string)programs["bridge"] == "0.3.0" && (string)programs["api"] == "0.3.0"
                && (string)programs["manager"] == CompatReport.Unrecognized);
            Dictionary<string, object> u8 = Map(body["u8"]);
            Expect("u8", (string)u8["version"] == "18.0" && (bool)u8["app_server_local"]);
            PatchFields(u8);
            foreach (object row in (object[])body["checks"])
            {
                Expect("check fields", Map(row).Count == 2 && (string)Map(row)["id"] != "port" && (string)Map(row)["id"] != "existing");
            }
            object[] sections = (object[])body["compat_sections"];
            Expect("sections", sections.Length == 2 && (int)Map(sections[0])["changes"] == 1 && Map(sections[1])["status"] == null);
        }

        static void PatchFields(Dictionary<string, object> u8)
        {
            object[] patches = (object[])u8["patches"];
            Expect("patch names", patches.Length == 4 && (string)Map(patches[2])["name"] == "U8ERP-SA");
            Expect("other patches", (int)u8["other_patches"] == 3);
            Expect("patch date", Map(patches[0])["installed"] == null);
            Expect("patch version", (string)Map(patches[1])["version"] == CompatReport.Unrecognized);
            Expect("patch address", (string)Map(patches[3])["version"] == CompatReport.Unrecognized);
        }

        static string Reported(string api, string powershell)
        {
            CompatReportInput input = Input();
            input.ApiVersion = api;
            input.Host.PowerShell = powershell;
            Dictionary<string, object> body = Read(CompatReport.Render(input));
            return (string)Map(body["programs"])["api"] + " " + (string)Map(body["windows"])["powershell"];
        }

        static void Versions()
        {
            string no = CompatReport.Unrecognized;
            Expect("version shapes", Reported("1.2.3-rc.4+build.5", "7") == "1.2.3-rc.4 7");
            Expect("version absent", Reported(null, "") == " ");
            Expect("version wrong", Reported("0.3", "1.2.3.4.5") == no + " " + no);
            Expect("version suffix", Reported("0.3.0-zhangsan", "5.1-beta") == no + " " + no);
            foreach (string address in new string[] { "10." + "1.2.3", "172." + "31.0.1", "192." + "168.1.1", "192.0.2.7", "203.0.113.5" })
            {
                Expect("address " + address, Reported(null, address) == " " + no);
            }
            Expect("version not address", Reported(null, "6.3.9600.17") == " 6.3.9600.17");
        }

        static void PatchNames()
        {
            string[] official = new string[]
            {
                "CP-U8V18.0-0001-123456-PUOM", "cp-u8v16.1-000002-123456-ST", "KB-U8V18.0-000002-123456-U8V180SP1",
                "KB1234567", "U8ERP-SA", "U8ERP-SCM-U8KCSN", "U8ERP-PUBLIC-COMMON2"
            };
            string[] other = new string[]
            {
                "U8ERP-PRIVATE-HOST", "U8ERP-SCM-zhangsan", "CP-U8V18.0-zhangsan",
                "CP-U8V18.0-000002-123456-zhangsan", "U8ERP-SA 张三"
            };
            CompatReportInput input = Input();
            input.Host.Products.Clear();
            foreach (string name in official)
            {
                Product(input.Host, name, "1.0", "20240101");
            }
            foreach (string name in other)
            {
                Product(input.Host, name, "1.0", "20240101");
            }
            Dictionary<string, object> u8 = Map(Read(CompatReport.Render(input))["u8"]);
            Expect("official names", ((object[])u8["patches"]).Length == official.Length);
            Expect("unofficial names", (int)u8["other_patches"] == other.Length);
        }

        // 一项读不出时记下它，其余照常；报告的检查项里有对应的一行。
        static void Unreadable()
        {
            List<string> read = new List<string>();
            List<string> failed = new List<string>();
            Action<string> one = delegate(string name)
            {
                if (name == "b")
                {
                    throw new UnauthorizedAccessException();
                }
                read.Add(name);
            };
            CompatPatches.Each(new string[] { "a", "b", "c" }, one, failed);
            Expect("each", read.Count == 2 && failed.Count == 1 && failed[0] == "b");
            bool thrown = false;
            try
            {
                CompatPatches.Each(new string[] { "b" }, one, null);
            }
            catch (UnauthorizedAccessException)
            {
                thrown = true;
            }
            Expect("each strict", thrown);
            CompatReportInput input = Input();
            string home = ProbeHost.RegisteredHome(input.Host, delegate { throw new UnauthorizedAccessException(); });
            input.Host.ProductsUnread = 2;
            Expect("lookup", home == null && input.Host.RegistrationUnread);
            List<string> ids = new List<string>();
            foreach (object row in (object[])Read(CompatReport.Render(input))["checks"])
            {
                ids.Add((string)Map(row)["id"]);
            }
            Expect("unread checks", ids.Contains("u8_registration") && ids.Contains("u8_install_records")
                && ids.Contains("u8_app_service") && ids.Contains("signatures"));
        }

        static void Signatures()
        {
            Dictionary<string, object> signatures = Map(Read(CompatReport.Render(Input()))["signatures"]);
            Expect("summary", (string)signatures["summary"] == "mismatch:2");
            Expect("counts", (int)Map(signatures["counts"])["ok"] == 2 && (int)Map(signatures["counts"])["missing"] == 1);
            object[] features = (object[])signatures["features"];
            Dictionary<string, object> pu = Map(features[0]);
            Dictionary<string, object> sa = Map(features[1]);
            Dictionary<string, object> st = Map(features[2]);
            Expect("feature", (string)sa["feature"] == "sa" && (string)sa["status"] == "mismatch" && (int)sa["ok"] == 1);
            Expect("problem", (string)Map(((object[])sa["problems"])[0])["member"] == "Save");
            Expect("no member", !Map(((object[])pu["problems"])[0]).ContainsKey("member"));
            Expect("ok counted", (int)st["ok"] == 1 && !st.ContainsKey("problems"));
        }

        // 本机一个组件都没有、补丁很多时仍在上限内，略去的条数写明。
        static void Size()
        {
            CompatReportInput input = Input();
            input.Host.SigEntries = new List<SigEntry>();
            foreach (SigNeed need in SigTable.Build())
            {
                SigEntry entry = new SigEntry();
                entry.Need = need;
                SigJudge.Set(entry, "missing", "ProgID 未注册");
                input.Host.SigEntries.Add(entry);
            }
            for (int i = 0; i < 400; i++)
            {
                Product(input.Host, "CP-U8V18.0-" + (100000 + i) + "-241008-SA", "12.0.0.0", "20240101");
            }
            string text = CompatReport.Render(input);
            Expect("size", Encoding.UTF8.GetByteCount(text) + 3 <= CompatReport.MaxBytes);
            Dictionary<string, object> body = Read(text);
            Expect("omitted", (int)Map(body["u8"])["patches_omitted"] > 0 && text.Contains("\"problems_omitted\""));
            Expect("every feature", ((object[])Map(body["signatures"])["features"]).Length > 30);
        }
    }
}
