using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace U8CoManager
{
    /// <summary>U8 连接服务当前配置的 U8 应用服务器。</summary>
    public sealed class AppServerConnection
    {
        public string Server { get; set; }

        /// <summary>保存时核对，避免覆盖其他会话的修改。</summary>
        public string Revision { get; set; }

        /// <summary>未单独指定数据库服务器时为真，保存后数据库服务器地址随之更新。</summary>
        public bool DatabaseServerFollows { get; set; }
    }

    public sealed class AppServerTest
    {
        public string Server { get; set; }
        public string Account { get; set; }
        public string Year { get; set; }
        public string Operator { get; set; }
        public string Password { get; set; }
        public string Date { get; set; }
    }

    public sealed class AppServerReport
    {
        public bool Ok { get; set; }
        public string Error { get; set; }
        public string Message { get; set; }
        public string Server { get; set; }
        public string Operator { get; set; }
        public string OperatorName { get; set; }
        public bool DatabaseOk { get; set; }

        public string Summary
        {
            get { return Message ?? (Ok ? "登录成功，账套数据库已连通。" : "测试未通过。"); }
        }
    }

    public sealed class AppServerSave
    {
        public bool Saved { get; set; }
        public bool RestartRequired { get; set; }
        public bool DatabaseServerFollows { get; set; }

        /// <summary>保存命令附带的测试结果，可能为 null。</summary>
        public AppServerReport Report { get; set; }
    }

    /// <summary>U8 连接服务的 U8 应用服务器配置。密码仅经标准输入传递。</summary>
    public interface IAppServerCommands
    {
        AppServerConnection Show();
        AppServerReport Test(AppServerTest request);
        AppServerSave Save(AppServerTest request, string revision);
    }

    /// <summary>u8co-bridge.exe --app-server 的输入和输出，纯函数。</summary>
    public static class AppServerJson
    {
        public const string Conflict = "conflict";
        const string NoResult = "U8 连接服务程序未返回结果。";

        public static string Input(AppServerTest request)
        {
            Dictionary<string, string> body = new Dictionary<string, string>
            {
                { "server", Trim(request.Server) },
                { "acc", Trim(request.Account) },
                { "year", Trim(request.Year) },
                { "operator", Trim(request.Operator) },
                { "password", request.Password ?? "" }
            };
            string date = Trim(request.Date);
            if (date.Length > 0)
            {
                body["date"] = date;
            }
            return new JavaScriptSerializer().Serialize(body);
        }

        static string Trim(string text)
        {
            return (text ?? "").Trim();
        }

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

        public static AppServerConnection Connection(JsonMap map)
        {
            Good(map);
            return new AppServerConnection
            {
                Server = map.Text("server"),
                Revision = map.Text("revision"),
                DatabaseServerFollows = map.Flag("database_server_follows")
            };
        }

        /// <summary>带 database_ok 的是测试结果，否则是命令拒绝执行。</summary>
        public static AppServerReport Report(JsonMap map)
        {
            if (!map.Keys.Contains("database_ok"))
            {
                Good(map);
            }
            return new AppServerReport
            {
                Ok = map.Flag("ok"),
                Error = map.Text("error") ?? (map.Flag("ok") ? null : map.Text("code")),
                Message = map.Text("message"),
                Server = map.Text("server"),
                Operator = map.Text("operator"),
                OperatorName = map.Text("operator_name"),
                DatabaseOk = map.Flag("database_ok")
            };
        }

        public static AppServerSave Save(JsonMap map)
        {
            bool saved = map.Flag("ok");
            bool tested = map.Keys.Contains("database_ok");
            if (!saved && !tested)
            {
                throw Refused(map);
            }
            return new AppServerSave
            {
                Saved = saved,
                RestartRequired = map.Flag("restart_required"),
                DatabaseServerFollows = map.Flag("database_server_follows"),
                Report = tested ? Report(map) : null
            };
        }
    }
}
