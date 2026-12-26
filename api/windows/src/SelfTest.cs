using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co.ApiHost
{
    // --selftest：只测纯逻辑，不启动 Python，不读写文件。
    internal static class SelfTest
    {
        public static int RunAll()
        {
            Action[] tests = { Options, CheckConfigJson, Parse, Rejects, Edit, Json, Quoting, Block, LogNames, Paths, ChildEnv, StartReason, Limits };
            int failed = 0;
            foreach (Action test in tests)
            {
                try
                {
                    test();
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.Error.WriteLine("失败 " + test.Method.Name + "：" + ex.Message);
                }
            }
            Console.WriteLine("selftest " + (tests.Length - failed) + "/" + tests.Length);
            return failed == 0 ? ExitCodes.Ok : ExitCodes.Failed;
        }

        static void Equal(string want, string got)
        {
            if (!string.Equals(want, got, StringComparison.Ordinal))
            {
                throw new Exception("应为 [" + want + "]，得到 [" + got + "]");
            }
        }

        static void True(bool value, string what)
        {
            if (!value)
            {
                throw new Exception(what);
            }
        }

        static void Throws<T>(Action action, string what) where T : Exception
        {
            try
            {
                action();
            }
            catch (T)
            {
                return;
            }
            throw new Exception("没有拒绝：" + what);
        }

        static void Options()
        {
            HostOptions run = HostOptions.Parse(new[] { "--root", @"C:\a", "--run", "keys", "list", "--root" });
            True(run.Mode == HostMode.Run, "--run");
            Equal("keys list --root", string.Join(" ", run.RunArgs));
            HostOptions service = HostOptions.Parse(new[] { "--root", @"C:\a", "--service-name", "x" });
            True(service.Mode == HostMode.Service, "缺省为服务方式");
            Equal("x", service.ServiceName);
            Throws<UsageException>(delegate { HostOptions.Parse(new string[0]); }, "没有 --root");
            Throws<UsageException>(delegate { HostOptions.Parse(new[] { "--root" }); }, "--root 没有值");
            Throws<UsageException>(delegate { HostOptions.Parse(new[] { "--root", "a", "--health", "--console" }); }, "两个动作");
            Throws<UsageException>(delegate { HostOptions.Parse(new[] { "--root", "a", "--stop-event", "e" }); }, "--stop-event 单用");
            Throws<UsageException>(delegate { HostOptions.Parse(new[] { "--root", "a", "--run" }); }, "--run 没有命令");
        }

        const string Sample = "\uFEFF# 说明\r\nU8CO_API_PORT = 18090 \r\n\r\nU8CO_READONLY_EXCEPTIONS=[{\"a\":\"b=c\"}]\nU8CO_ACCOUNTS=\n\n";

        static void CheckConfigJson()
        {
            HostOptions check = HostOptions.Parse(new[] { "--root", "a", "--check-config", "--json" });
            True(check.Mode == HostMode.CheckConfig && check.Json, "--check-config --json");
            True(!HostOptions.Parse(new[] { "--root", "a", "--check-config" }).Json, "缺省不是 JSON");
            Throws<UsageException>(delegate { HostOptions.Parse(new[] { "--root", "a", "--health", "--json" }); }, "--json 配别的动作");
            True(HostOptions.Parse(new[] { "--root", "a", "--check-config", "--skip-tls" }).SkipTls, "--skip-tls");
            Throws<UsageException>(delegate { HostOptions.Parse(new[] { "--root", "a", "--set-settings", "--skip-tls" }); }, "--skip-tls 配别的动作");
            EnvFile file = EnvFile.Parse("U8CO_TLS_CERT_FILE=c\nU8CO_API_PORT=99999\nU8CO_TLS_KEY_FILE=k");
            file.RemoveTls();
            Equal("{\"U8CO_API_PORT\":\"99999\"}", SettingsCommands.AsciiJson(file.Values));
            Equal("{\"ok\":true,\"warnings\":[]}", SettingsCommands.CheckJson(null));
            Equal("{\"ok\":false,\"code\":\"config_invalid\",\"message\":\"\\u7aef x\"}", SettingsCommands.CheckJson("端 x"));
        }

        static void Parse()
        {
            EnvFile file = EnvFile.Parse(Sample);
            Equal("18090", file.Get("U8CO_API_PORT"));
            Equal("[{\"a\":\"b=c\"}]", file.Get("U8CO_READONLY_EXCEPTIONS"));
            True(file.Values.ContainsKey("U8CO_ACCOUNTS"), "空值保留");
            Equal("", file.Get("U8CO_NOT_SET"));
        }

        static void Rejects()
        {
            string[] bad = { "U8CO_A=1\nU8CO_A=2", "PATH=x", "PYTHONPATH=x", "u8co_a=1", "U8CO_A", "=1", "U8CO_A=\"x\"", "U8CO_A=a\tb" };
            foreach (string text in bad)
            {
                string one = text;
                Throws<SettingsException>(delegate { EnvFile.Parse(one); }, one);
            }
        }

        static void Edit()
        {
            EnvFile file = EnvFile.Parse(Sample);
            file.Set("U8CO_API_PORT", "18091");
            file.Set("U8CO_READONLY_EXCEPTIONS", null);
            file.Set("U8CO_API_HOST", "127.0.0.1");
            Equal("# 说明\r\nU8CO_API_PORT=18091\r\n\r\nU8CO_ACCOUNTS=\r\nU8CO_API_HOST=127.0.0.1\r\n", file.Text());
            Equal(file.Text(), EnvFile.Parse(file.Text()).Text());
            Throws<SettingsException>(delegate { file.Set("PATH", null); }, "删除不认识的名称");
            Throws<SettingsException>(delegate { file.Set("U8CO_A", "x\r\nU8CO_B=1"); }, "值里换行");
        }

        static void Json()
        {
            EnvFile file = EnvFile.Parse("U8CO_B=1\nU8CO_DIR=C:\\数据");
            Equal("{\"U8CO_B\":\"1\",\"U8CO_DIR\":\"C:\\\\\\u6570\\u636e\"}", SettingsCommands.AsciiJson(file.Values));
            SettingsCommands.Apply(file, "{\"U8CO_B\":null,\"U8CO_C\":\"\\u6570\"}");
            Equal("数", file.Get("U8CO_C"));
            True(!file.Values.ContainsKey("U8CO_B"), "null 为删除");
            foreach (string text in new[] { "", "[]", "x", "{\"U8CO_C\":1}" })
            {
                string one = text;
                Throws<SettingsException>(delegate { SettingsCommands.Apply(file, one); }, one);
            }
        }

        static void Quoting()
        {
            Equal("a", CommandLine.Quote("a"));
            Equal("\"\"", CommandLine.Quote(""));
            Equal("\"a b\"", CommandLine.Quote("a b"));
            Equal("\"C:\\a b\\\\\"", CommandLine.Quote("C:\\a b\\"));
            Equal("\"a\\\\\\\"b\"", CommandLine.Quote("a\\\"b"));
            Equal("C:\\a\\", CommandLine.Quote("C:\\a\\"));
            Equal("\"C:\\p q\\python.exe\" -m x", CommandLine.Join("C:\\p q\\python.exe", new[] { "-m", "x" }));
        }

        static void Block()
        {
            SortedDictionary<string, string> env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            env["b"] = "2";
            env["A"] = "1";
            Equal("A=1\0b=2\0\0", CommandLine.EnvironmentBlock(env));
        }

        static void LogNames()
        {
            DateTime today = new DateTime(2026, 3, 10, 9, 0, 0);
            Equal("service-20260310.log", DailyLog.FileName(today));
            True(!DailyLog.Expired("service-20260310.log", today, 1), "当天保留");
            True(DailyLog.Expired("service-20260309.log", today, 1), "保留一天时删前一天");
            True(!DailyLog.Expired("service-20260309.log", today, 2), "保留两天");
            True(!DailyLog.Expired("service-2026030x.log", today, 1), "名字不符");
            True(!DailyLog.Expired("audit-20200101.log", today, 1), "别的文件");
        }

        static void Paths()
        {
            True(HostConfig.IsAbsolute(@"C:\a b\数据"), "盘符路径");
            True(!HostConfig.IsAbsolute(@"\a"), "没有盘符");
            True(!HostConfig.IsAbsolute(@"\\server\share"), "网络路径");
            True(!HostConfig.IsAbsolute("a"), "相对路径");
            HostConfig config = new HostConfig("r", "a", EnvFile.Parse("U8CO_API_PORT=70000\nU8CO_AUDIT_DIR=logs\nU8CO_SERVICE_LOG_DAYS=0"));
            string text = string.Join("|", config.Problems().ToArray());
            True(text.Contains("U8CO_API_PORT") && text.Contains("U8CO_AUDIT_DIR") && text.Contains("U8CO_SERVICE_LOG_DAYS"), "应报三项：" + text);
        }

        static void ChildEnv()
        {
            Hashtable inherited = new Hashtable();
            inherited["Path"] = "p";
            inherited["PYTHONPATH"] = "x";
            inherited["u8co_accounts"] = "999";
            HostConfig config = new HostConfig("r", "a", EnvFile.Parse("U8CO_ACCOUNTS=801\nU8CO_SERVICE_SID=S-1-5-80-1"));
            SortedDictionary<string, string> env = config.ChildEnvironment(inherited);
            True(env.Count == 3, "只剩 Path、U8CO_ACCOUNTS 和运行目录");
            Equal("r", env["U8CO_RUNTIME_ROOT"]);
            Equal("801", env["U8CO_ACCOUNTS"]);
            Equal("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", HostConfig.ServiceSid("TrustedInstaller"));
            Equal("-X utf8 -u -B -m u8co_api keys", CommandLine.Args(HostConfig.PythonArgs("u8co_api", new[] { "keys" })));
        }

        static void StartReason()
        {
            Equal("原因", HostConfig.LastLine("警告\r\n原因\r\n"));
            True(HostConfig.LastLine(" ").Length > 0, "没有说明时也要有原因");
        }

        static void Limits()
        {
            True(new HostConfig("r", "a", EnvFile.Parse("")).GraceSeconds == 100, "缺省宽限");
            True(new HostConfig("r", "a", EnvFile.Parse("U8CO_SHUTDOWN_GRACE=x")).GraceSeconds == 100, "写错按缺省");
            True(new HostConfig("r", "a", EnvFile.Parse("U8CO_SHUTDOWN_GRACE=7")).GraceSeconds == 7, "宽限");
            True(new HostConfig("r", "a", EnvFile.Parse("")).LogDays == 30, "缺省保留天数");
        }
    }
}
