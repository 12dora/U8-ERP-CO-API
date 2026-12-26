using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace U8Co
{
    // 账套名称缓存与 --accounts 的纯逻辑自检。由 AdminSelfTest.Run 调用。
    internal static class AccountNamesSelfTest
    {
        public static void Run()
        {
            Args();
            Parsing();
            Sorting();
            Files();
            Throttle();
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("account_names " + name);
            }
        }

        static void Args()
        {
            BridgeArgs args = BridgeArgs.Parse(new string[] { "--accounts", "--root", "C:\\x\\y", "--json" });
            Expect("args", args != null && args.Mode == AccountNames.Mode && args.Json
                && AdminCli.Owns(AccountNames.Mode) && AdminCli.NeedsAdmin(AccountNames.Mode));
            Expect("args foreign", BridgeArgs.Parse(new string[] { "--accounts", "--acc", "801" }) == null);
        }

        static void Parsing()
        {
            SortedDictionary<string, string> parsed = AccountNames.Parse(
                "{\"802\":\" 示例账套二 \",\"801\":\"示例账套一\",\"80\":\"短\",\"8012\":\"长\",\"abc\":\"非数字\",\"803\":\"   \",\"804\":123,\"805\":null}");
            Expect("count", parsed.Count == 2);
            Expect("801", parsed["801"] == "示例账套一");
            Expect("802 trimmed", parsed["802"] == "示例账套二");
            Expect("empty", AccountNames.Parse("").Count == 0 && AccountNames.Parse(null).Count == 0);
            Expect("damaged json", AccountNames.Parse("{broken").Count == 0 && AccountNames.Parse("[1,2]").Count == 0);
            List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>();
            rows.Add(new KeyValuePair<string, string>(" 803 ", " 示例账套三 "));
            rows.Add(new KeyValuePair<string, string>("801", "示例账套一"));
            rows.Add(new KeyValuePair<string, string>("bad", "忽略"));
            rows.Add(new KeyValuePair<string, string>("804", "  "));
            SortedDictionary<string, string> collected = AccountNames.Collect(rows);
            Expect("collect", collected.Count == 2 && collected["801"] == "示例账套一" && collected["803"] == "示例账套三");
        }

        static void Sorting()
        {
            SortedDictionary<string, string> names = AccountNames.Parse("{\"803\":\"丙\",\"801\":\"甲\",\"802\":\"乙\"}");
            AdminResult result = AccountNames.BuildResult(names);
            Expect("exit", result.Exit == AdminCli.Ok && (bool)result.Body["ok"]);
            List<object> list = (List<object>)result.Body["accounts"];
            Expect("sorted order", list.Count == 3
                && (string)((Dictionary<string, object>)list[0])["acc"] == "801"
                && (string)((Dictionary<string, object>)list[1])["acc"] == "802"
                && (string)((Dictionary<string, object>)list[2])["acc"] == "803");
            Expect("text lines", result.Text == "801 甲\r\n802 乙\r\n803 丙");
            AdminResult empty = AccountNames.BuildResult(new SortedDictionary<string, string>(StringComparer.Ordinal));
            Expect("empty json", SigReport.AsciiJson(empty.Body) == "{\"ok\":true,\"accounts\":[]}");
            Expect("empty text", empty.Text == AccountNames.EmptyText);
        }

        static void Files()
        {
            string dir = Path.Combine(Path.GetTempPath(), "u8co-accnames-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "account-names.json");
                Expect("missing", AccountNames.ReadFile(path).Count == 0);
                SortedDictionary<string, string> first = AccountNames.Parse("{\"802\":\"乙\",\"801\":\"甲\"}");
                Expect("write first", AccountNames.SaveToFile(path, first));
                SortedDictionary<string, string> readBack = AccountNames.ReadFile(path);
                Expect("read back", readBack.Count == 2 && readBack["801"] == "甲" && readBack["802"] == "乙");
                DateTime stamp = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(path, stamp);
                Expect("unchanged skip", !AccountNames.SaveToFile(path, first));
                Expect("unchanged mtime", File.GetLastWriteTimeUtc(path) == stamp);
                SortedDictionary<string, string> second = AccountNames.Parse("{\"801\":\"甲\",\"802\":\"乙改\"}");
                Expect("changed write", Save(path, second));
                Expect("changed read", AccountNames.ReadFile(path)["802"] == "乙改");
                File.WriteAllText(path, "{broken", Encoding.UTF8);
                Expect("damaged read", AccountNames.ReadFile(path).Count == 0);
                Expect("damaged replace", Save(path, new SortedDictionary<string, string>(StringComparer.Ordinal)));
                Expect("damaged fixed", File.ReadAllText(path, Encoding.UTF8) == "{}");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        static bool Save(string path, SortedDictionary<string, string> names)
        {
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                return AccountNames.SaveToFile(path, names);
            }
            return AccountNames.SaveToFile(path, names, delegate(string p, string text)
            {
                File.WriteAllText(p, text, new UTF8Encoding(false));
            });
        }

        static void Throttle()
        {
            DateTime t0 = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
            Expect("initial", AccountNames.ShouldAttempt(false, DateTime.MinValue, DateTime.MinValue, t0));
            Expect("in flight", !AccountNames.ShouldAttempt(true, DateTime.MinValue, DateTime.MinValue, t0));
            Expect("attempt within 10m", !AccountNames.ShouldAttempt(false, DateTime.MinValue, t0, t0.AddMinutes(9)));
            Expect("attempt at 10m", AccountNames.ShouldAttempt(false, DateTime.MinValue, t0, t0.AddMinutes(10)));
            Expect("success within 24h", !AccountNames.ShouldAttempt(false, t0, t0, t0.AddHours(23)));
            Expect("success at 24h", AccountNames.ShouldAttempt(false, t0, t0, t0.AddHours(24)));
            Expect("clock back", AccountNames.ShouldAttempt(false, t0, t0, t0.AddMinutes(-1)));
        }
    }
}
