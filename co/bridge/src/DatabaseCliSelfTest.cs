using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace U8Co
{
    // --selftest 的 --database 部分：命令行、输入校验、权限清单、授权脚本、结论和错误归类。不连库。
    internal static class DatabaseCliSelfTest
    {
        public static void Run()
        {
            Args();
            Input();
            Address();
            Saving();
            Logins();
            Revisions();
            Temporaries();
            Facts();
            TableFacts();
            Grants();
            Conditions();
            Script();
            ScriptLogins();
            Verdict();
            LedgerVerdict();
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("database cli " + name);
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
            return Refused(delegate { DatabaseCli.CheckFlags(opts, opts.Value(DatabaseCli.Mode)); }).Length == 0;
        }

        static void Args()
        {
            BridgeArgs args = Parse("--database set --root C:\\x\\y --force --expect none --json");
            Expect("args set", args != null && args.Mode == DatabaseCli.Mode && args.Force && args.Json);
            Expect("args values", args.Value(DatabaseCli.Mode) == "set" && args.Value("--expect") == "none");
            Expect("args verb", Parse("--database") == null && Parse("--database draft") == null);
            Expect("args admin", AdminCli.NeedsAdmin(DatabaseCli.Mode));
            Foreign();
        }

        static void Foreign()
        {
            Expect("args foreign", Parse("--write-policy set --force") == null && Parse("--errors --expect none") == null);
            Expect("args other mode", Parse("--write-policy show --user a") == null && Parse("--database set --confirm a") == null);
            Expect("args expect shared", Parse("--write-policy set --expect none") != null);
            Expect("args fit", Fits("--database set --force") && Fits("--database clear --expect none")
                && Fits("--database script --user a"));
            Expect("args misplaced", !Fits("--database test --force") && !Fits("--database show --expect none")
                && !Fits("--database set --user a"));
        }

        static string Taken(string json)
        {
            return Refused(delegate { DatabaseCli.Take(new BridgeConfig(), json, "bad_input", "标准输入"); });
        }

        // 每种拒绝都不能带出密码。
        static void Input()
        {
            BridgeConfig cfg = new BridgeConfig();
            DatabaseCli.Take(cfg, "{\"user\":\"u8co_sql\",\"password\":\"DEMO-001\"}", "bad_input", "标准输入");
            Expect("input", cfg.SqlUser == "u8co_sql" && cfg.SqlPassword == "DEMO-001");
            string[] bad = new string[]
            {
                "{\"user\":\"SA\",\"password\":\"DEMO-001\"}", "{\"user\":\"a;b\",\"password\":\"DEMO-001\"}",
                "{\"user\":\"a\",\"password\":\"DEMO-001;\"}", "{\"user\":\"a\",\"password\":\"DEMO-001\",\"x\":1}",
                "{\"user\":\" \",\"password\":\"DEMO-001\"}", "{\"password\":\"DEMO-001\"}", "{\"user\":\"a\",\"password\":DEMO-001}",
                "[\"DEMO-001\"]"
            };
            foreach (string one in bad)
            {
                string said = Taken(one);
                Expect("input refused " + one, said.StartsWith("bad_input ", StringComparison.Ordinal) && !said.Contains("DEMO-001"));
            }
        }

        // server 按 JSON 原文给出；null 为不带这个键。
        static string Stdin(string server)
        {
            string tail = server == null ? "}" : ",\"server\":" + server + "}";
            return "{\"user\":\"u8co_sql\",\"password\":\"DEMO-001\"" + tail;
        }

        static BridgeConfig Typed(string server)
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.U8Server = "u8.example.com";
            DatabaseCli.Take(cfg, Stdin(server), "bad_input", "标准输入");
            return cfg;
        }

        static bool Connects(BridgeConfig cfg, string address)
        {
            return cfg.SqlAddress == address && AccConnStore.SqlFallbackSeed(cfg).Contains("Data Source=" + address + ";");
        }

        static void Address()
        {
            Expect("address default", Connects(Typed(null), "u8.example.com"));
            Expect("address plain", Connects(Typed("\"192.0.2.10\""), "192.0.2.10"));
            Expect("address port", Connects(Typed("\"192.0.2.10,14330\""), "192.0.2.10,14330"));
            Expect("address instance", Connects(Typed("\"db.example.com\\\\U8\""), "db.example.com\\U8"));
            string[] bad = new string[]
            {
                "\"a;b\"", "\"192.0.2.10, 14330\"", "\"a\\tb\"", "\"a'b\"", "\"\"", "null", "1433",
                "\"" + new string('a', 256) + "\""
            };
            foreach (string one in bad)
            {
                string said = Taken(Stdin(one));
                Expect("address refused " + one, said.StartsWith("bad_input ", StringComparison.Ordinal) && !said.Contains("DEMO-001"));
            }
        }

        // 与 u8Server 相同的地址不写进 sql.json；标准输入不带 server 时不沿用原来的。
        static void Saving()
        {
            Expect("file default", !DatabaseCli.FileBody(Typed(null)).ContainsKey("server"));
            Expect("file same", !DatabaseCli.FileBody(Typed("\"U8.example.com\"")).ContainsKey("server"));
            BridgeConfig cfg = Typed("\"192.0.2.10,14330\"");
            Expect("file other", (string)DatabaseCli.FileBody(cfg)["server"] == "192.0.2.10,14330");
            DatabaseCli.Take(cfg, Stdin(null), "bad_input", "标准输入");
            Expect("address reset", cfg.SqlServer == null && cfg.SqlAddress == "u8.example.com");
        }

        // 连接串解析器会改写的登录名一律拒绝，否则带空白的 sa 能绕过比较。
        static void Logins()
        {
            string[] bad = new string[]
            {
                "sa", "Sa", " sa", "sa ", "\tsa", "\"sa\"", "'sa'", "a;b", "DOMAIN\\op001", "", " ", "a\r\nb", new string('a', 129)
            };
            foreach (string login in bad)
            {
                Expect("login " + login, Rejected(login));
            }
            Expect("login plain", !Rejected("u8co_sql") && !Rejected("a]b'c") && !Rejected("op 001"));
        }

        static bool Rejected(string login)
        {
            try
            {
                BridgeConfig.CheckSqlUser(login);
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }

        static void Revisions()
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.U8Server = "u8.example.com";
            byte[] raw = System.Text.Encoding.UTF8.GetBytes("\uFEFF" + Stdin("\"192.0.2.10\""));
            string revision = DatabaseCli.Load(cfg, raw);
            Expect("revision", revision == Crypto.Hex(Crypto.Sha256(raw)) && cfg.SqlAddress == "192.0.2.10");
            Expect("revision none", DatabaseCli.Load(new BridgeConfig(), null) == "none");
        }

        static void Temporaries()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "u8co-selftest-" + Guid.NewGuid().ToString("n"));
            string path = System.IO.Path.Combine(dir, "sql.json");
            string hex = new string('a', 32);
            string[] kept = new string[] { path, path + ".lock", path + ".old.tmp", path + "." + hex + ".bak", path + "x." + hex + ".tmp" };
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                foreach (string file in kept)
                {
                    System.IO.File.WriteAllText(file, "x");
                }
                System.IO.File.WriteAllText(path + "." + hex + ".tmp", "x");
                AdminFile.RemoveAbandoned(path);
                Expect("temporaries", System.IO.Directory.GetFiles(dir).Length == kept.Length);
                PrivateFiles(dir);
            }
            finally
            {
                System.IO.Directory.Delete(dir, true);
            }
        }

        // 只在 Windows 上有意义：接连建的每个文件都不继承目录的权限。
        static void PrivateFiles(string dir)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                return;
            }
            foreach (string name in new string[] { "private1", "private2" })
            {
                string path = System.IO.Path.Combine(dir, name);
                AdminFile.CreatePrivate(path).Dispose();
                Expect("private " + name, System.IO.File.GetAccessControl(path).AreAccessRulesProtected);
            }
        }

        static GrantFacts Sample(bool write, bool all)
        {
            GrantFacts facts = new GrantFacts();
            facts.Server = "192.0.2.10,14330";
            facts.ReadAccounts.Add("802");
            if (write)
            {
                facts.WriteAccounts.Add("801");
            }
            if (write && all)
            {
                facts.TableAccounts.Add("801");
            }
            facts.Reports = all;
            facts.Orphans = all;
            facts.Sampling = all;
            facts.ReportCheck = all;
            facts.Ledger = all ? IdemLedger.Name : "";
            return facts;
        }

        static BridgeConfig Site()
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.AllowedAccounts = new string[] { "801", "802", "803" };
            cfg.ReadOnlyAccounts = new string[] { "802", "803" };
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { "803" };
            rule.Open = new string[] { "sale_order#create" };
            cfg.ReadOnlyExceptions = new ReadOnlyExceptionRule[] { rule };
            cfg.U8Server = "u8.example.com";
            cfg.SqlServer = "192.0.2.10,14330";
            return cfg;
        }

        static string Joined(List<string> list)
        {
            return string.Join(",", list.ToArray());
        }

        static void Facts()
        {
            GrantFacts facts = GrantFacts.Of(Site());
            Expect("facts server", facts.Server == "192.0.2.10,14330");
            Expect("facts", Joined(facts.WriteAccounts) == "801,803" && Joined(facts.ReadAccounts) == "802");
            Expect("facts plain", facts.TableAccounts.Count == 0 && !facts.ReportCheck);
            BridgeConfig cfg = Site();
            cfg.LicenseSampleMinutes = 0;
            Expect("facts no sampling", !GrantFacts.Of(cfg).Sampling);
            cfg.LicenseSampleMinutes = 5;
            Expect("facts sampling", GrantFacts.Of(cfg).Sampling);
        }

        // 工作表只对开了第二级写入的测试账套授权；只读账套要有放行相应写入的例外。
        static void TableFacts()
        {
            BridgeConfig cfg = Site();
            cfg.TestAccounts = new string[] { "801", "802", "803" };
            Expect("tables off", GrantFacts.Of(cfg).TableAccounts.Count == 0);
            cfg.EnableReplicatedWrites = true;
            Expect("tables writable", Joined(GrantFacts.Of(cfg).TableAccounts) == "801");
            cfg.ReadOnlyExceptions[0].Open = new string[] { "ia/post#post" };
            ReadOnlyExceptionRule opened = new ReadOnlyExceptionRule();
            opened.Accounts = new string[] { "803" };
            opened.Open = new string[] { "openings/post#post:ia" };
            cfg.ReadOnlyExceptions = new ReadOnlyExceptionRule[] { opened };
            Expect("tables opened", Joined(GrantFacts.Of(cfg).TableAccounts) == "801,803");
        }

        static string Labels(List<GrantItem> items, bool required)
        {
            List<string> labels = new List<string>();
            foreach (GrantItem item in items)
            {
                if (item.Required == required)
                {
                    labels.Add(item.Label);
                }
            }
            return Joined(labels).Replace(',', '|');
        }

        static string Labels(string scope, bool writable, GrantFacts facts, bool required)
        {
            return Labels(SqlGrants.For(scope, writable, facts), required);
        }

        static void Grants()
        {
            GrantFacts plain = Sample(false, false);
            GrantFacts full = Sample(true, true);
            Expect("read account", Labels(SqlGrants.ForAccount("802", plain), true) == "SELECT");
            Expect("write account", Labels(SqlGrants.ForAccount("801", Sample(true, false)), true)
                == "SELECT|INSERT|UPDATE|DELETE|EXECUTE");
            // 同一项权限两行都要时只列一次，任一行必需即必需。
            Expect("merged", Labels(SqlGrants.ForAccount("801", full), true)
                == "SELECT|INSERT|UPDATE|DELETE|EXECUTE|CREATE TABLE|ALTER SCHEMA::dbo"
                && Labels(SqlGrants.ForAccount("801", full), false) == "VIEW DEFINITION");
            Expect("read only site", Labels(SqlGrants.Temp, false, plain, true) == "" && Labels(SqlGrants.Server, false, plain, false) == ""
                && Labels(SqlGrants.Ledger, false, plain, true) == "" && Labels(SqlGrants.Meta, false, plain, true) == "");
            string system = Labels(SqlGrants.UfSystem, false, plain, true);
            Expect("system read", system.Contains("SELECT UA_AccountDatabase") && !system.Contains("UPDATE") && !system.Contains("DELETE"));
            string more = Labels(SqlGrants.UfSystem, true, full, true);
            Expect("system write", more.Contains("UPDATE UA_Identity") && more.Contains("DELETE UA_TaskLog")
                && more.Contains("UPDATE UA_Account_sub"));
        }

        static void Conditions()
        {
            GrantFacts facts = Sample(false, false);
            Expect("sampling off", !Labels(SqlGrants.UfSystem, false, facts, true).Contains("UA_TaskLog"));
            facts.Sampling = true;
            Expect("sampling on", Labels(SqlGrants.UfSystem, false, facts, true).Contains("SELECT UA_TaskLog"));
            facts.ReportCheck = true;
            Expect("report check", Labels(SqlGrants.Server, false, facts, false) == "VIEW SERVER STATE");
        }

        static int Count(string text, string part)
        {
            return Regex.Matches(text, Regex.Escape(part)).Count;
        }

        static void Script()
        {
            string plain = SqlGrantScript.Build("u8co_sql", Sample(false, false));
            Expect("script password", plain.Contains("SET @password = N'';") && plain.Contains("CREATE LOGIN [u8co_sql] WITH PASSWORD = N''"));
            Expect("script read only", !plain.Contains("CREATE DATABASE") && !plain.Contains("GRANT INSERT")
                && !plain.Contains("N'tempdb'") && !plain.Contains("VIEW SERVER STATE") && !plain.Contains("可写账套的权限"));
            Expect("script server", plain.Contains("连接的数据库服务器：192.0.2.10,14330\r\n"));
            Expect("script accounts", plain.Contains("a.cAcc_Id IN (N'802')") && !plain.Contains("801")
                && plain.Contains("N'UFDATA_' + RTRIM(a.cAcc_Id) + N'_' + CONVERT(varchar(4), a.iBeginYear) + N''"));
            FullScript();
            // 登录名里的引号和方括号要转义：语句嵌在字符串里，引号加倍两次。
            string odd = SqlGrantScript.Build("a]b'c", Sample(false, false));
            Expect("script quoting", odd.Contains("SUSER_ID(N'a]b''c')") && odd.Contains("[a]]b''c]") && odd.Contains("SUSER_SID(N''a]b''''c'')"));
            Expect("script file", SqlGrantScript.FileName("a]b c_1.x") == "u8co-grant-a_b_c_1.x.sql");
        }

        static void FullScript()
        {
            string full = SqlGrantScript.Build("u8co_sql", Sample(true, true));
            Expect("script full", full.Contains("CREATE DATABASE [" + IdemLedger.Name + "]") && full.Contains("N'UFMeta_801', N'UFMeta_802'")
                && full.Contains("GRANT VIEW SERVER STATE TO [u8co_sql];") && full.Contains("GRANT ALTER ON SCHEMA::dbo TO [u8co_sql];")
                && full.Contains("每次启动都重建 tempdb"));
            Expect("script ledger owner", Count(full, "EXEC (N'") == IdemLedgerSql.SetupStatements().Length);
        }

        // 先核对全部库，再建登录和授权；出错即停；只有失去登录的同名用户才重新对应。
        static void ScriptLogins()
        {
            string full = SqlGrantScript.Build("u8co_sql", Sample(true, true));
            int check = full.IndexOf("IF @conflicts > 0 RAISERROR", StringComparison.Ordinal);
            int login = full.IndexOf("CREATE LOGIN", StringComparison.Ordinal);
            int apply = full.IndexOf("', 1, @why OUTPUT;", StringComparison.Ordinal);
            Expect("script order", check > 0 && check < login && login < apply);
            Expect("script stops", full.Contains("BEGIN TRY") && full.Contains("END CATCH;") && !full.Contains("THROW"));
            Expect("script orphan", full.Contains("DATALENGTH(@sid) <> 16 OR EXISTS (SELECT 1 FROM sys.server_principals"));
        }

        // 台账表结构不可用时换登录解决不了，--force 也不保存。
        static void LedgerVerdict()
        {
            Expect("ledger schema", IdemLedgerSql.SchemaProblem("3") == null && IdemLedgerSql.SchemaProblem("0") != null
                && IdemLedgerSql.SchemaProblem(null) != null && !DatabaseCli.MaySave(DatabaseCheck.LedgerSchema, true));
        }

        static DatabaseState State(bool required, string state)
        {
            DatabaseState one = new DatabaseState();
            one.Required = required;
            one.State = state;
            return one;
        }

        static string Judged(params DatabaseState[] states)
        {
            return DatabaseCheck.Judge(new List<DatabaseState>(states));
        }

        static void Verdict()
        {
            DatabaseState good = State(true, DatabaseState.Ok);
            DatabaseState lacking = State(true, DatabaseState.Lacking);
            Expect("verdict ok", Judged(good, State(false, DatabaseState.Lacking), State(false, DatabaseState.Unreachable)) == null);
            Expect("verdict missing", Judged(good, lacking) == DatabaseCheck.RightMissing);
            Expect("verdict unreachable", Judged(lacking, State(true, DatabaseState.Unreachable)) == DatabaseCheck.DatabaseUnreachable);
            Expect("classify", DatabaseCheck.Classify(18456) == DatabaseCheck.LoginRefused
                && DatabaseCheck.Classify(4060) == DatabaseCheck.DatabaseUnreachable
                && DatabaseCheck.Classify(53) == DatabaseCheck.ServerUnreachable && DatabaseCheck.Classify(-2) == DatabaseCheck.ServerUnreachable);
            Expect("force", DatabaseCli.MaySave(null, false) && !DatabaseCli.MaySave(DatabaseCheck.RightMissing, false)
                && DatabaseCli.MaySave(DatabaseCheck.RightMissing, true) && DatabaseCli.MaySave(DatabaseCheck.DatabaseUnreachable, true)
                && !DatabaseCli.MaySave(DatabaseCheck.LoginRefused, true) && !DatabaseCli.MaySave(DatabaseCheck.ServerUnreachable, true));
        }
    }
}
