using System;
using System.Collections.Generic;

namespace U8Co
{
    // --probe-host 的 U8 版本识别、安装目录说明和签名问题清单。只测纯逻辑。由 AdminSelfTest.Run 调用。
    internal static class ProbeU8SelfTest
    {
        // 登录组件的文件版本、安装记录名称（| 分隔）、应认出的版本（null 为认不出）。
        static readonly string[][] Versions = new string[][]
        {
            new string[] { "18.0.2302.1", "U8ERP-SA|CP-U8V18.0-0001-123456-SA|KB-U8V18.0-000002-123456-ST", "18.0" },
            new string[] { null, "U8ERP-SA|CP-U8V18.0-0001-123456-SA|KB-U8V18.0-000002-123456-ST", "18.0" },
            new string[] { "18.0.0.1", "U8ERP-SA", "18.0" },
            new string[] { null, "CP-U8V16.5-0001-123456-SA|KB-U8V16.5-000002-123456-ST", "16.5" },
            new string[] { null, "kb-u8v16.1-000002-123456-ST", "16.1" },
            new string[] { "16.0.0.0", "U8ERP-SA", "16.0" },
            // 升级过的机器留着旧补丁记录：以登录组件为准；读不到时不猜。
            new string[] { "18.0.1.1", "CP-U8V16.0-0001-123456-SA|CP-U8V18.0-0001-123456-SA", "18.0" },
            new string[] { null, "CP-U8V16.0-0001-123456-SA|CP-U8V18.0-0001-123456-SA", null },
            // 组件自身的版本号、读不出的版本号不算。
            new string[] { "1.0.0.0", "U8ERP-SA", null },
            new string[] { "x", "U8ERP-SA", null },
            new string[] { null, "", null }
        };

        public static void Run()
        {
            Recognizes();
            Judges();
            AppServices();
            Titles();
            Lists();
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("probe u8 " + name);
            }
        }

        static List<object> Products(string names)
        {
            List<object> list = new List<object>();
            foreach (string name in names.Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                list.Add(CompatPatches.Row(name, "yonyou", "12.0.0.0", ""));
            }
            return list;
        }

        static void Recognizes()
        {
            for (int i = 0; i < Versions.Length; i++)
            {
                string[] one = Versions[i];
                Expect("version " + i, U8Version.Recognize(one[0], Products(one[1])) == one[2]);
            }
        }

        static HostFacts Host(string home, string file)
        {
            HostFacts facts = new HostFacts();
            facts.Major = 10;
            facts.Os64 = true;
            facts.DotNetRelease = 533320;
            facts.PowerShell = "5.1.1";
            facts.U8Home = home;
            facts.LoginFileVersion = file;
            facts.U8AppService = "running";
            facts.Signatures = new Dictionary<string, object>();
            facts.Signatures["summary"] = "ok";
            facts.Port = ProbeHost.DefaultPort;
            return facts;
        }

        static Dictionary<string, object> Check(AdminResult result, string id)
        {
            foreach (Dictionary<string, object> check in (List<object>)result.Body["checks"])
            {
                if ((string)check["id"] == id)
                {
                    return check;
                }
            }
            return null;
        }

        static string State(string file)
        {
            Dictionary<string, object> check = Check(ProbeJudge.Result(Host(@"C:\U8SOFT", file)), "u8_version");
            return (string)check["state"] + " " + (string)check["text"];
        }

        static void Judges()
        {
            Expect("verified", State("18.0.0.1") == "ok U8 V18.0");
            Expect("other", State("16.5.0.1").StartsWith("warn U8 V16.5 未经验证，", StringComparison.Ordinal));
            Expect("unknown", State(null).StartsWith("warn 未能识别 U8 版本，", StringComparison.Ordinal));
            AdminResult other = ProbeJudge.Result(Host(@"C:\U8SOFT", "16.5.0.1"));
            Expect("warn only", other.Exit == 0 && (string)other.Body["u8_version"] == "16.5");
            HostFacts none = Host(null, null);
            none.HomeProblem = @"目录不存在：D:\none";
            AdminResult missing = ProbeJudge.Result(none);
            Expect("no home", missing.Body["u8_version"] == null && Check(missing, "u8_version") == null);
            Expect("home reason", (string)Check(missing, "u8_home")["text"] == none.HomeProblem);
        }

        static void AppServices()
        {
            HostFacts running = Host(@"C:\U8SOFT", "18.0.0.1");
            Dictionary<string, object> ok = Check(ProbeJudge.Result(running), "u8_app_service");
            Expect("app svc running", (string)ok["state"] == "ok" && ((string)ok["text"]).Contains("U8FAGHttpPool"));
            foreach (string status in new string[] { "stopped", "other" })
            {
                HostFacts stopped = Host(@"C:\U8SOFT", "18.0.0.1");
                stopped.U8AppService = status;
                AdminResult result = ProbeJudge.Result(stopped);
                Dictionary<string, object> item = Check(result, "u8_app_service");
                Expect("app svc " + status, result.Exit == 0 && (string)item["state"] == "warn"
                    && ((string)item["text"]).Contains("启动 U8FAGHttpPool"));
            }
            foreach (string status in new string[] { "missing", null })
            {
                HostFacts absent = Host(@"C:\U8SOFT", "18.0.0.1");
                absent.U8AppService = status;
                AdminResult result = ProbeJudge.Result(absent);
                Dictionary<string, object> item = Check(result, "u8_app_service");
                Expect("app svc absent " + (status ?? "null"), result.Exit == 0 && (string)item["state"] == "warn"
                    && ((string)item["text"]).Contains("确认本机为 U8 应用服务器"));
            }
        }

        static void Titles()
        {
            foreach (SigNeed need in SigTable.Build())
            {
                Expect("title " + need.Feature, SigTitles.Of(need.Feature) != need.Feature);
            }
        }

        static SigEntry Entry(string feature, string member, string status)
        {
            SigEntry entry = new SigEntry();
            entry.Need = new SigNeed();
            entry.Need.Feature = feature;
            entry.Need.Routes = "/u8co/v1/vouchers/load";
            entry.Need.ProgId = "Demo.Class";
            entry.Need.Member = member;
            SigJudge.Set(entry, status, "");
            return entry;
        }

        static void Lists()
        {
            List<SigEntry> entries = new List<SigEntry>();
            entries.Add(Entry("sa", "Save", "mismatch"));
            entries.Add(Entry("sa", "Save", "mismatch"));
            entries.Add(Entry("sa", "Init", "ok"));
            entries.Add(Entry("sa", "Delete", "unknown"));
            entries.Add(Entry("pu", "", "missing"));
            entries.Add(Entry("st", "Load", "unknown"));
            HostFacts facts = Host(@"C:\U8SOFT", "18.0.0.1");
            facts.Signatures = SigReport.Build(entries, DateTime.UtcNow);
            AdminResult result = ProbeJudge.Result(facts);
            List<object> rows = (List<object>)result.Body["signature_problems"];
            Expect("problem rows", rows.Count == 2);
            Dictionary<string, object> sale = (Dictionary<string, object>)rows[0];
            Expect("problem feature", (string)sale["feature"] == "sa" && (string)sale["title"] == "销售单据");
            List<object> parts = (List<object>)sale["components"];
            Expect("problem components", parts.Count == 1 && (string)parts[0] == "Demo.Class.Save");
            Expect("problem routes", ((List<object>)sale["routes"]).Count == 1);
            Expect("problem progid", (string)((List<object>)((Dictionary<string, object>)rows[1])["components"])[0] == "Demo.Class");
            Expect("problem count", ((string)Check(result, "signatures")["text"]).StartsWith("2 个功能", StringComparison.Ordinal));
            Expect("no report", SigReport.Broken(null).Count == 0);
        }
    }
}
