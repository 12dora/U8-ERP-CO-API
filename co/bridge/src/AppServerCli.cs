using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --app-server test|set 的标准输入。
    internal sealed class AppServerInput
    {
        public string Server;
        public LoginCheckInput Login;
    }

    // --app-server 的一次登录与账套数据库连通测试结果。
    internal sealed class AppServerCheck
    {
        public string Server;
        public string Operator;
        public string OperatorName;
        public bool DatabaseOk;
        // 通过时为 null。
        public string Error;
        public string Message;

        public bool Ok
        {
            get { return Error == null; }
        }

        public Dictionary<string, object> Body()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = Ok;
            body["server"] = Server;
            if (Operator != null)
            {
                body["operator"] = Operator;
                body["operator_name"] = OperatorName ?? "";
            }
            body["database_ok"] = DatabaseOk;
            if (Error != null)
            {
                body["error"] = Error;
                body["code"] = Error;
            }
            body["message"] = Message;
            return body;
        }
    }

    // --app-server show|test|set：查看、测试和更改 config.json 的 u8Server。
    // 不影响运行中的服务；每次登录用完即关；密码仅从标准输入读取，不进输出、报错和审计。
    internal static class AppServerCli
    {
        public const string Mode = "--app-server";
        public const int LoginWaitMs = 30000;
        public static readonly string[] Verbs = new string[] { "show", "test", "set" };
        static readonly string[] InputKeys = new string[] { "server", "acc", "year", "operator", "password", "date" };

        // 自检用：代替真实 U8 登录与查库测试。用完设回 null。
        internal static Func<AppServerInput, AppServerCheck> TestHook;

        public static AdminResult Run(BridgeArgs opts)
        {
            AdminRoot.Require(opts);
            string verb = opts.Value(Mode);
            CheckFlags(opts, verb);
            if (verb == "show")
            {
                return Show();
            }
            AppServerInput input = ParseInput(AdminRoot.ReadInput());
            return verb == "test" ? Report(RunTest(input)) : Set(opts, input);
        }

        internal static void CheckFlags(BridgeArgs opts, string verb)
        {
            if (opts.Value("--expect") != null && verb != "set")
            {
                throw new AdminRefusal("bad_request", "--expect 仅用于 set");
            }
        }

        internal static AppServerInput ParseInput(string text)
        {
            Dictionary<string, object> map = AdminRoot.JsonObject(text, "bad_input", "标准输入");
            CheckInputKeys(map);
            string server = NeedString(map, "server");
            CheckServer(server);
            LoginCheckInput login = new LoginCheckInput();
            login.Acc = CheckAccount(NeedString(map, "acc"));
            login.Year = CheckYear(NeedString(map, "year"));
            login.Operator = CheckOperator(NeedString(map, "operator"));
            login.Password = NeedPassword(map);
            login.Date = OptionalDate(map);
            AppServerInput input = new AppServerInput();
            input.Server = server;
            input.Login = login;
            return input;
        }

        static void CheckInputKeys(Dictionary<string, object> map)
        {
            foreach (string key in map.Keys)
            {
                if (Array.IndexOf(InputKeys, key) < 0)
                {
                    throw new AdminRefusal("bad_input", "输入含未知字段 " + key);
                }
            }
        }

        static string NeedString(Dictionary<string, object> map, string key)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || !(raw is string))
            {
                throw new AdminRefusal("bad_input", "缺少字符串字段 " + key);
            }
            return (string)raw;
        }

        static void CheckServer(string server)
        {
            try
            {
                ConfigRules.CheckServer(server);
            }
            catch (InvalidOperationException ex)
            {
                throw new AdminRefusal("bad_input", ex.Message);
            }
        }

        static string CheckAccount(string acc)
        {
            if (!ConfigRules.AccountDigits(acc))
            {
                throw new AdminRefusal("bad_input", "账套号必须是 3 位数字");
            }
            return acc;
        }

        static string CheckYear(string year)
        {
            if (year.Length != 4)
            {
                throw new AdminRefusal("bad_input", "年度必须是 4 位数字");
            }
            for (int i = 0; i < 4; i++)
            {
                if (year[i] < '0' || year[i] > '9')
                {
                    throw new AdminRefusal("bad_input", "年度必须是 4 位数字");
                }
            }
            return year;
        }

        static string CheckOperator(string op)
        {
            if (!ConfigRules.OperatorCode(op))
            {
                throw new AdminRefusal("bad_input", "操作员编码无效");
            }
            return op;
        }

        static string NeedPassword(Dictionary<string, object> map)
        {
            string password = NeedString(map, "password");
            if (password.Length == 0)
            {
                throw new AdminRefusal("bad_input", "密码不能为空");
            }
            return password;
        }

        static string OptionalDate(Dictionary<string, object> map)
        {
            object raw;
            if (!map.TryGetValue("date", out raw) || raw == null)
            {
                return null;
            }
            string text = raw as string;
            if (text == null)
            {
                throw new AdminRefusal("bad_input", "date 必须是字符串");
            }
            if (text.Length == 0)
            {
                return null;
            }
            DateTime day;
            if (!DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw new AdminRefusal("bad_input", "登录日期须为 YYYY-MM-DD");
            }
            return text;
        }

        static byte[] ReadConfigRaw()
        {
            return ReadRaw(Paths.ConfigFile);
        }

        static Dictionary<string, object> DecodeConfig(byte[] raw)
        {
            using (StreamReader reader = new StreamReader(new MemoryStream(raw), Encoding.UTF8, true))
            {
                return AdminRoot.JsonObject(reader.ReadToEnd(), "config_invalid", "config.json");
            }
        }

        static string Revision(byte[] raw)
        {
            return Crypto.Hex(Crypto.Sha256(raw));
        }

        // sql.json 不存在或未指定 server 时，数据库服务器地址随 u8Server 走。
        internal static bool DatabaseServerFollows(string sqlPath)
        {
            if (!File.Exists(sqlPath))
            {
                return true;
            }
            try
            {
                Dictionary<string, object> map = AdminRoot.JsonObject(
                    File.ReadAllText(sqlPath, Encoding.UTF8), "config_invalid", "sql.json");
                object raw;
                string server = map.TryGetValue("server", out raw) ? raw as string : null;
                return string.IsNullOrEmpty(server) || server.Trim().Length == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static AdminResult Show()
        {
            return ShowFrom(Paths.ConfigFile, Paths.SqlFile);
        }

        static AdminResult Report(AppServerCheck check)
        {
            AdminResult result = AdminResult.Done(check.Body(), check.Message);
            result.Exit = check.Ok ? AdminCli.Ok : AdminCli.Negative;
            return result;
        }

        static AppServerCheck RunTest(AppServerInput input)
        {
            Func<AppServerInput, AppServerCheck> hook = TestHook;
            if (hook != null)
            {
                return hook(input);
            }
            BridgeConfig cfg = LoginCheckCli.Prepare();
            cfg.U8Server = input.Server;
            AccConnStore.Clear();
            AuditDraft draft = LoginCheckCli.NewDraft();
            try
            {
                ApiResult login = LoginCheckCli.Check(cfg, input.Login, draft, LoginWaitMs);
                AuditLog.Write(cfg, draft, login.Code, "", null);
                string opName = login.Body != null && login.Body.ContainsKey("operator_name")
                    ? Convert.ToString(login.Body["operator_name"], CultureInfo.InvariantCulture) : "";
                string dbError = ProbeDatabase(AccConnStore.Cached(input.Login.Acc));
                return FinishCheck(input.Server, input.Login.Operator, opName, dbError);
            }
            catch (BridgeException ex)
            {
                AuditLog.Fail(cfg, draft, ex, null);
                return FormatLoginFailure(input.Server, ex);
            }
        }

        internal static AppServerCheck FinishCheck(string server, string op, string opName, string dbError)
        {
            AppServerCheck check = new AppServerCheck();
            check.Server = server;
            check.Operator = op;
            check.OperatorName = opName ?? "";
            if (dbError == null)
            {
                check.DatabaseOk = true;
                string who = check.OperatorName.Length > 0 ? op + " " + check.OperatorName : op;
                check.Message = "登录成功：" + who + "，账套数据库已连通";
                return check;
            }
            check.DatabaseOk = false;
            check.Error = dbError;
            check.Message = dbError == DatabaseCheck.LoginRefused
                ? "已登录 " + server + "，但账套数据库拒绝登录"
                : "已登录 " + server + "，但无法打开账套数据库";
            return check;
        }

        internal static AppServerCheck FormatLoginFailure(string server, BridgeException ex)
        {
            AppServerCheck check = new AppServerCheck();
            check.Server = server;
            check.DatabaseOk = false;
            if (ex.Code == "timeout")
            {
                check.Error = DatabaseCheck.ServerUnreachable;
                check.Message = "无法连接 " + server + "，等待超时，请核对服务器地址和网络";
                return check;
            }
            if (ex.Code == "internal")
            {
                check.Error = DatabaseCheck.ServerUnreachable;
                check.Message = "无法连接 " + server + "，请核对服务器地址和网络";
                return check;
            }
            check.Error = ex.Code;
            check.Message = ex.Code == "login_failed"
                ? "登录失败（" + server + "）：" + ex.Message
                : ex.Message;
            return check;
        }

        // 用登录返回的连接打开账套数据库并执行 SELECT 1，超时按 AccConnStore.ProbeTimeoutSeconds。
        static string ProbeDatabase(string oledb)
        {
            if (string.IsNullOrEmpty(oledb))
            {
                return DatabaseCheck.DatabaseUnreachable;
            }
            try
            {
                SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(AccConnStore.ToSqlClient(oledb, null));
                builder.Pooling = false;
                builder.ApplicationName = "u8co-app-server-test";
                using (SqlConnection conn = new SqlConnection(builder.ConnectionString))
                {
                    conn.Open();
                    using (SqlCommand cmd = new SqlCommand("SELECT 1", conn))
                    {
                        cmd.CommandTimeout = AccConnStore.ProbeTimeoutSeconds;
                        cmd.ExecuteScalar();
                    }
                }
                return null;
            }
            catch (SqlException ex)
            {
                return DatabaseCheck.Classify(ex.Number);
            }
            catch (Exception)
            {
                return DatabaseCheck.DatabaseUnreachable;
            }
        }

        static AdminResult Set(BridgeArgs opts, AppServerInput input)
        {
            return ApplySet(opts, input);
        }

        internal static AdminResult ApplySet(BridgeArgs opts, AppServerInput input)
        {
            AppServerCheck check = RunTest(input);
            if (!check.Ok)
            {
                return Report(check);
            }
            string oldServer;
            bool changed;
            string revision;
            BridgeConfig cfg;
            using (AdminFile.Lock(Paths.ConfigFile))
            {
                byte[] raw = ReadConfigRaw();
                revision = Revision(raw);
                if (!WritePolicyDoc.Expected(opts.Value("--expect"), revision))
                {
                    return Conflict();
                }
                Dictionary<string, object> map = DecodeConfig(raw);
                cfg = SetAccess.Current(map);
                oldServer = cfg.U8Server;
                changed = !string.Equals(oldServer, input.Server, StringComparison.Ordinal);
                if (changed)
                {
                    bool bom;
                    string updated = SetAccess.Edited(map, "u8Server", new JavaScriptSerializer().Serialize(input.Server), out bom);
                    AdminFile.RemoveAbandoned(Paths.ConfigFile);
                    AdminFile.Replace(Paths.ConfigFile, updated, bom, null);
                    revision = Revision(ReadConfigRaw());
                }
            }
            bool follows = DatabaseServerFollows(Paths.SqlFile);
            if (changed)
            {
                Audit(cfg, oldServer, input.Server, follows);
            }
            return SavedResult(check, changed, follows, revision);
        }

        internal static AdminResult ShowFrom(string configPath, string sqlPath)
        {
            byte[] raw = ReadRaw(configPath);
            BridgeConfig cfg = SetAccess.Current(DecodeConfig(raw));
            return ShowResult(cfg.U8Server, Revision(raw), DatabaseServerFollows(sqlPath));
        }

        internal static AdminResult ShowResult(string server, string revision, bool follows)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["server"] = server;
            body["revision"] = revision;
            body["database_server_follows"] = follows;
            return AdminResult.Done(body, "U8 应用服务器 " + server);
        }

        static byte[] ReadRaw(string path)
        {
            if (!File.Exists(path))
            {
                throw new AdminRefusal("config_invalid", "运行目录中未找到 config.json");
            }
            return File.ReadAllBytes(path);
        }

        internal static AdminResult SavedResult(AppServerCheck check, bool changed, bool follows, string revision)
        {
            Dictionary<string, object> body = check.Body();
            body["changed"] = changed;
            body["restart_required"] = changed;
            body["database_server_follows"] = follows;
            body["revision"] = revision;
            string head = !changed ? "U8 应用服务器未变化，未写入文件"
                : follows ? "已保存 U8 应用服务器，重启服务后生效（数据库服务器地址将随之更新）"
                : "已保存 U8 应用服务器，重启服务后生效";
            return AdminResult.Done(body, head + "\r\n" + check.Message);
        }

        static AdminResult Conflict()
        {
            return AdminResult.Fail(AdminCli.Failed, "conflict", "U8 应用服务器设置已被其他会话修改，请重新核对后再保存");
        }

        static void Audit(BridgeConfig cfg, string oldServer, string newServer, bool follows)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["old"] = oldServer;
            fields["new"] = newServer;
            fields["database_server_follows"] = follows;
            AuditEvent.SetDir(cfg.AuditLog);
            AuditEvent.Write("app_server_changed", fields);
        }
    }
}
