using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace U8CoManager
{
    /// <summary>U8 连接服务当前使用的数据库连接。不含密码。</summary>
    public sealed class DatabaseConnection
    {
        /// <summary>为假时使用 U8 登录的数据库连接。</summary>
        public bool Dedicated { get; set; }

        public string User { get; set; }
        /// <summary>专用账号连接用的数据库服务器。</summary>
        public string Server { get; set; }

        /// <summary>服务器地址在 sql.json 中单独指定；否则取自 U8 配置。</summary>
        public bool ServerSpecified { get; set; }

        /// <summary>保存和恢复时核对，避免覆盖别处的修改。</summary>
        public string Revision { get; set; }
    }

    public sealed class DatabaseLogin
    {
        public string User { get; set; }
        public string Password { get; set; }

        /// <summary>数据库服务器；为空时用 U8 配置的地址。</summary>
        public string Server { get; set; }
    }

    /// <summary>一个数据库的测试结果。</summary>
    public sealed class DatabaseState
    {
        public const string Ok = "ok";
        public const string Lacking = "missing";
        public const string Unreachable = "unreachable";

        public string Name { get; set; }
        public bool Required { get; set; }
        public string State { get; set; }
        public string[] Missing { get; set; }

        /// <summary>缺少也不影响结论的权限。</summary>
        public string[] Optional { get; set; }

        public Level Level
        {
            get { return State == Ok ? Level.Good : Required ? Level.Bad : Level.Warn; }
        }

        public string StateText
        {
            get { return State == Ok ? "正常" : State == Lacking ? "缺少权限" : State == Unreachable ? "无法访问" : State; }
        }

        public string Detail
        {
            get
            {
                List<string> parts = new List<string>();
                Part(parts, "缺少 ", Missing);
                Part(parts, "可选权限未授予 ", Optional);
                string text = string.Join("；", parts.ToArray());
                if (Required || State == Ok)
                {
                    return text;
                }
                return text.Length == 0 ? "非必需" : text + "（非必需）";
            }
        }

        static void Part(List<string> parts, string label, string[] rights)
        {
            if (rights != null && rights.Length > 0)
            {
                parts.Add(label + string.Join("、", rights));
            }
        }
    }

    public sealed class DatabaseReport
    {
        public const string RightMissing = "right_missing";
        public const string DatabaseUnreachable = "database_unreachable";

        public DatabaseReport()
        {
            Databases = new List<DatabaseState>();
        }

        /// <summary>不通过的原因代码；登录成功且不缺必需的权限时为 null。</summary>
        public string Error { get; set; }

        public bool Ok
        {
            get { return Error == null; }
        }

        /// <summary>命令给出的说明，可能没有。</summary>
        public string Message { get; set; }

        public List<DatabaseState> Databases { get; private set; }

        /// <summary>测试连接的数据库服务器，可能没有。</summary>
        public string Server { get; set; }

        public string Summary
        {
            get { return Message ?? (Ok ? "登录成功，需要的权限齐全。" : "没有通过。"); }
        }

        /// <summary>登录能用、只是权限或个别数据库有问题时可以仍然保存；与 --database set --force 一致。</summary>
        public bool Forceable
        {
            get { return Error == RightMissing || Error == DatabaseUnreachable; }
        }
    }

    /// <summary>一次测试结果和它对应的设置版本、服务器；两者有一个变了就不再显示。</summary>
    public sealed class DatabaseTest
    {
        readonly string _revision;
        readonly string _server;

        public DatabaseTest(DatabaseReport report, DatabaseConnection asked, DateTime time)
        {
            Report = report;
            Time = time;
            _revision = asked.Revision;
            _server = report.Server ?? asked.Server;
        }

        public DatabaseReport Report { get; private set; }
        public DateTime Time { get; private set; }

        public bool For(DatabaseConnection current)
        {
            return current != null && current.Revision == _revision && string.Equals(current.Server, _server, StringComparison.OrdinalIgnoreCase);
        }
    }

    public sealed class DatabaseSave
    {
        public bool Saved { get; set; }

        /// <summary>保存命令附带的测试结果，可能没有。</summary>
        public DatabaseReport Report { get; set; }
    }

    public sealed class GrantScript
    {
        public string Text { get; set; }
        public string FileName { get; set; }
    }

    /// <summary>U8 连接服务的数据库连接。密码只经标准输入传递。</summary>
    public interface IDatabaseCommands
    {
        DatabaseConnection Show();

        /// <summary>login 为 null 时测试已保存的专用账号。</summary>
        DatabaseReport Test(DatabaseLogin login);

        /// <summary>命令先测试，通过才保存；force 时缺权限也保存。</summary>
        DatabaseSave Save(DatabaseLogin login, string revision, bool force);

        /// <summary>删除专用账号，改回 U8 的连接。</summary>
        void Clear(string revision);

        GrantScript Script(string user);
        void SaveScript(string file, string script);
    }

    /// <summary>u8co-bridge.exe --database 的输入和输出，纯函数。</summary>
    public static class DatabaseJson
    {
        public const string Conflict = "conflict";
        const string NoResult = "U8 连接服务程序没有返回结果。";

        public static string Input(DatabaseLogin login)
        {
            if (login == null)
            {
                return null;
            }
            Dictionary<string, string> body = new Dictionary<string, string>
            {
                { "user", (login.User ?? "").Trim() }, { "password", login.Password ?? "" }
            };
            string server = (login.Server ?? "").Trim();
            if (server.Length > 0)
            {
                body["server"] = server;
            }
            return new JavaScriptSerializer().Serialize(body);
        }

        // 测试结果的错误代码在 error，命令拒绝执行时在 code。
        static ToolException Refused(JsonMap map)
        {
            return new ToolException(map.Text("message") ?? NoResult, map.Text("code") ?? map.Text("error"));
        }

        public static JsonMap Good(JsonMap map)
        {
            if (!map.Flag("ok"))
            {
                throw Refused(map);
            }
            return map;
        }

        public static DatabaseConnection Connection(JsonMap map)
        {
            Good(map);
            return new DatabaseConnection
            {
                Dedicated = map.Text("mode") == "dedicated", User = map.Text("user"), Server = map.Text("server"),
                ServerSpecified = map.Text("server_source") == "file", Revision = map.Text("revision")
            };
        }

        /// <summary>带数据库清单的是测试结果，否则是命令拒绝执行。仍然保存后 ok 为真，原因代码保留。</summary>
        public static DatabaseReport Report(JsonMap map)
        {
            if (!map.Keys.Contains("databases"))
            {
                Good(map);
            }
            DatabaseReport report = new DatabaseReport { Error = map.Text("error"), Message = map.Text("message"), Server = map.Text("server") };
            foreach (JsonMap item in map.Maps("databases"))
            {
                report.Databases.Add(new DatabaseState
                {
                    Name = item.Text("name"), Required = item.Flag("required"), State = item.Text("state"), Missing = item.List("missing"),
                    Optional = item.List("optional_missing")
                });
            }
            return report;
        }

        public static DatabaseSave Save(JsonMap map)
        {
            bool saved = map.Flag("ok") || map.Flag("restart_required");
            bool tested = map.Keys.Contains("databases");
            if (!saved && !tested)
            {
                throw Refused(map);
            }
            return new DatabaseSave { Saved = saved, Report = tested ? Report(map) : null };
        }

        public static GrantScript Script(JsonMap map)
        {
            Good(map);
            string text = map.Text("script");
            if (string.IsNullOrEmpty(text))
            {
                throw new ToolException(NoResult);
            }
            return new GrantScript { Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n"), FileName = map.Text("file_name") ?? "u8co-grant.sql" };
        }
    }
}
