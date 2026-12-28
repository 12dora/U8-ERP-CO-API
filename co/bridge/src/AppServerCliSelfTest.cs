using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace U8Co
{
    // --selftest 的 --app-server 部分：命令行、输入校验、结果判定、跟随判断与原子改写。不连 U8。
    internal static class AppServerCliSelfTest
    {
        public static void Run()
        {
            Args();
            Input();
            Results();
            Follows();
            ShowAndSet();
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("app-server cli " + name);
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
                return ex.Code + " " + ex.Message;
            }
        }

        static BridgeArgs Parse(string line)
        {
            return BridgeArgs.Parse(line.Split(' '));
        }

        static bool Fits(string line)
        {
            BridgeArgs opts = Parse(line);
            return Refused(delegate { AppServerCli.CheckFlags(opts, opts.Value(AppServerCli.Mode)); }).Length == 0;
        }

        static void Args()
        {
            BridgeArgs set = Parse("--app-server set --root C:\\x\\y --expect abc --json");
            Expect("args set", set != null && set.Mode == AppServerCli.Mode && set.Json
                && set.Value(AppServerCli.Mode) == "set" && set.Value("--expect") == "abc");
            Expect("args show", Parse("--app-server show --root C:\\x\\y --json") != null);
            Expect("args test", Parse("--app-server test --root C:\\x\\y --json") != null);
            Expect("args bad verb", Parse("--app-server") == null && Parse("--app-server clear") == null);
            Expect("args no force", Parse("--app-server set --force") == null);
            Expect("args no foreign", Parse("--app-server show --user a") == null && Parse("--app-server set --confirm a") == null);
            Expect("args admin", AdminCli.NeedsAdmin(AppServerCli.Mode));
            Expect("args fit", Fits("--app-server set --expect abc") && Fits("--app-server show") && Fits("--app-server test"));
            Expect("args expect misplaced", !Fits("--app-server show --expect abc") && !Fits("--app-server test --expect abc"));
        }

        static string Parsed(string json)
        {
            return Refused(delegate { AppServerCli.ParseInput(json); });
        }

        // 所有拒绝信息均不得带出密码。
        static void Input()
        {
            AppServerInput ok = AppServerCli.ParseInput(
                "{\"server\":\"192.0.2.20\",\"acc\":\"801\",\"year\":\"2026\",\"operator\":\"op001\",\"password\":\"DEMO-001\"}");
            Expect("input ok", ok.Server == "192.0.2.20" && ok.Login.Acc == "801" && ok.Login.Year == "2026"
                && ok.Login.Operator == "op001" && ok.Login.Password == "DEMO-001" && ok.Login.Date == null);
            AppServerInput dated = AppServerCli.ParseInput(
                "{\"server\":\"u8.example.com\",\"acc\":\"801\",\"year\":\"2026\",\"operator\":\"op001\",\"password\":\"DEMO-001\",\"date\":\"2026-01-15\"}");
            Expect("input date", dated.Login.Date == "2026-01-15");
            string[] bad = new string[]
            {
                "{\"server\":\"\",\"acc\":\"801\",\"year\":\"2026\",\"operator\":\"op001\",\"password\":\"DEMO-001\"}",
                "{\"server\":\"a b\",\"acc\":\"801\",\"year\":\"2026\",\"operator\":\"op001\",\"password\":\"DEMO-001\"}",
                "{\"server\":\"a;b\",\"acc\":\"801\",\"year\":\"2026\",\"operator\":\"op001\",\"password\":\"DEMO-001\"}",
                "{\"server\":\"192.0.2.20\",\"acc\":\"80\",\"year\":\"2026\",\"operator\":\"op001\",\"password\":\"DEMO-001\"}",
                "{\"server\":\"192.0.2.20\",\"acc\":\"801\",\"year\":\"26\",\"operator\":\"op001\",\"password\":\"DEMO-001\"}",
                "{\"server\":\"192.0.2.20\",\"acc\":\"801\",\"year\":\"2026\",\"operator\":\"op;1\",\"password\":\"DEMO-001\"}",
                "{\"server\":\"192.0.2.20\",\"acc\":\"801\",\"year\":\"2026\",\"operator\":\"op001\",\"password\":\"\"}",
                "{\"server\":\"192.0.2.20\",\"acc\":\"801\",\"year\":\"2026\",\"operator\":\"op001\",\"password\":\"DEMO-001\",\"date\":\"2026/01/15\"}",
                "{\"server\":\"192.0.2.20\",\"acc\":\"801\",\"year\":\"2026\",\"operator\":\"op001\",\"password\":\"DEMO-001\",\"extra\":1}"
            };
            foreach (string one in bad)
            {
                string said = Parsed(one);
                Expect("input bad " + one, said.StartsWith("bad_input ", StringComparison.Ordinal) && !said.Contains("DEMO-001"));
            }
        }

        static void Results()
        {
            ResultsOkAndDb();
            ResultsLoginFailures();
        }

        static void ResultsOkAndDb()
        {
            AppServerCheck good = AppServerCli.FinishCheck("192.0.2.20", "op001", "张三", null);
            Expect("good", good.Ok && good.DatabaseOk && good.Message.Contains("op001 张三"));
            AppServerCheck dbFail = AppServerCli.FinishCheck("192.0.2.20", "op001", "张三", DatabaseCheck.DatabaseUnreachable);
            Expect("db fail", !dbFail.Ok && !dbFail.DatabaseOk && dbFail.Error == DatabaseCheck.DatabaseUnreachable
                && dbFail.Message.Contains("192.0.2.20"));
            AppServerCheck dbRefused = AppServerCli.FinishCheck("192.0.2.20", "op001", "张三", DatabaseCheck.LoginRefused);
            Expect("db refused", !dbRefused.Ok && dbRefused.Error == DatabaseCheck.LoginRefused && dbRefused.Message.Contains("拒绝登录"));
        }

        static void ResultsLoginFailures()
        {
            AppServerCheck timeout = AppServerCli.FormatLoginFailure("192.0.2.99", new BridgeException(504, "timeout", "超时"));
            Expect("timeout", !timeout.Ok && timeout.Error == DatabaseCheck.ServerUnreachable && timeout.Message.Contains("192.0.2.99"));
            AppServerCheck comErr = AppServerCli.FormatLoginFailure("192.0.2.99", new BridgeException(500, "internal", "登录出错：COMException"));
            Expect("com err", !comErr.Ok && comErr.Error == DatabaseCheck.ServerUnreachable
                && comErr.Message.Contains("192.0.2.99") && !comErr.Message.Contains("COMException"));
            ResultsLoginRefused();
        }

        static void ResultsLoginRefused()
        {
            AppServerCheck loginErr = AppServerCli.FormatLoginFailure("192.0.2.20", new BridgeException(422, "login_failed", "口令错误"));
            Expect("login err", !loginErr.Ok && loginErr.Error == "login_failed"
                && loginErr.Message.Contains("192.0.2.20") && loginErr.Message.Contains("口令错误"));
            AppServerCheck notAllowed = AppServerCli.FormatLoginFailure("192.0.2.20", new BridgeException(403, "account_not_allowed", "账套不在允许列表内"));
            Expect("not allowed", !notAllowed.Ok && notAllowed.Error == "account_not_allowed" && notAllowed.Message == "账套不在允许列表内");
        }

        static void Follows()
        {
            string dir = TempDir();
            string sql = Path.Combine(dir, "sql.json");
            try
            {
                Expect("follows no file", AppServerCli.DatabaseServerFollows(sql));
                File.WriteAllText(sql, "{\"user\":\"u8co_sql\",\"password\":\"DEMO-001\"}", Encoding.UTF8);
                Expect("follows no server", AppServerCli.DatabaseServerFollows(sql));
                File.WriteAllText(sql, "{\"user\":\"u8co_sql\",\"password\":\"DEMO-001\",\"server\":\"192.0.2.21\"}", Encoding.UTF8);
                Expect("follows explicit", !AppServerCli.DatabaseServerFollows(sql));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        static void ShowAndSet()
        {
            string dir = TempDir();
            string cfgPath = Path.Combine(dir, "config.json");
            string initial = "{\r\n  \"listenPrefix\": \"http://+:18089/u8co/\",\r\n  \"u8Server\": \"192.0.2.10\",\r\n"
                + "  \"allowedAccounts\": [\"801\"],\r\n  \"allowedClients\": [\"127.0.0.1\"]\r\n}\r\n";
            try
            {
                // 带 BOM 的文件：保存后 BOM 保留。
                byte[] initialBytes = Encoding.UTF8.GetBytes("\uFEFF" + initial);
                File.WriteAllBytes(cfgPath, initialBytes);
                string rev = Crypto.Hex(Crypto.Sha256(initialBytes));
                CheckShowAndSaved(initial, rev);
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    RunWindowsSet(dir, cfgPath, initial, rev);
                }
            }
            finally
            {
                AppServerCli.TestHook = null;
                Directory.Delete(dir, true);
            }
        }

        static void CheckShowAndSaved(string initial, string rev)
        {
            AdminResult shown = AppServerCli.ShowResult("192.0.2.10", rev, true);
            Expect("show", shown.Exit == AdminCli.Ok && (string)shown.Body["server"] == "192.0.2.10"
                && (bool)shown.Body["database_server_follows"] && rev.Length == 64);

            List<KeyValuePair<string, string>> edits = new List<KeyValuePair<string, string>>();
            edits.Add(new KeyValuePair<string, string>("u8Server", "\"192.0.2.20\""));
            Expect("splice u8Server", JsonSplice.Set(initial, edits) == initial.Replace("192.0.2.10", "192.0.2.20"));

            AppServerCheck ok = AppServerCli.FinishCheck("192.0.2.20", "op001", "张三", null);
            AdminResult savedFollows = AppServerCli.SavedResult(ok, true, true, rev);
            Expect("saved follows", savedFollows.Exit == AdminCli.Ok && (bool)savedFollows.Body["changed"]
                && (bool)savedFollows.Body["restart_required"] && (bool)savedFollows.Body["database_server_follows"]
                && savedFollows.Text.Contains("数据库服务器地址将随之更新"));
            AdminResult savedSame = AppServerCli.SavedResult(ok, false, false, rev);
            Expect("saved unchanged", savedSame.Exit == AdminCli.Ok && !(bool)savedSame.Body["changed"]
                && !(bool)savedSame.Body["restart_required"]);
        }

        static void RunWindowsSet(string dir, string cfgPath, string initial, string rev)
        {
            string prevRoot = Paths.Root;
            try
            {
                Paths.SetRoot(dir);
                Expect("win show", (string)AppServerCli.ShowFrom(cfgPath, Path.Combine(dir, "sql.json")).Body["server"] == "192.0.2.10");
                AppServerCli.TestHook = delegate(AppServerInput x)
                {
                    return AppServerCli.FormatLoginFailure(x.Server, new BridgeException(422, "login_failed", "口令错误"));
                };
                AdminResult failed = SetCase(dir, rev, "192.0.2.20");
                Expect("set failed", failed.Exit == AdminCli.Negative && ReadText(cfgPath) == initial);
                CheckWindowsSaved(dir, cfgPath, initial, rev);
            }
            finally
            {
                Paths.SetRoot(prevRoot);
            }
        }

        static void CheckWindowsSaved(string dir, string cfgPath, string initial, string rev)
        {
            AppServerCli.TestHook = delegate(AppServerInput x)
            {
                return AppServerCli.FinishCheck(x.Server, x.Login.Operator, "张三", null);
            };
            AdminResult saved = SetCase(dir, rev, "192.0.2.20");
            byte[] rawAfter = File.ReadAllBytes(cfgPath);
            Expect("set saved", saved.Exit == AdminCli.Ok && (bool)saved.Body["changed"]
                && (bool)saved.Body["restart_required"] && (bool)saved.Body["database_server_follows"]);
            Expect("set bytes", ReadText(cfgPath) == initial.Replace("192.0.2.10", "192.0.2.20")
                && rawAfter[0] == 0xEF && rawAfter[1] == 0xBB && rawAfter[2] == 0xBF);

            AdminResult conflict = SetCase(dir, rev, "192.0.2.30");
            Expect("set conflict", conflict.Exit == AdminCli.Failed && (string)conflict.Body["code"] == "conflict");

            AdminResult same = SetCase(dir, (string)saved.Body["revision"], "192.0.2.20");
            Expect("set unchanged", same.Exit == AdminCli.Ok && !(bool)same.Body["changed"] && !(bool)same.Body["restart_required"]);
        }

        static AdminResult SetCase(string dir, string revision, string server)
        {
            string payload = "{\"server\":\"" + server + "\",\"acc\":\"801\",\"year\":\"2026\",\"operator\":\"op001\",\"password\":\"DEMO-001\"}";
            return AppServerCli.ApplySet(
                Parse("--app-server set --root " + dir + " --expect " + revision + " --json"),
                AppServerCli.ParseInput(payload));
        }

        static string ReadText(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            return Encoding.UTF8.GetString(bytes, skip, bytes.Length - skip);
        }

        static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "u8co-appserver-" + Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
