namespace U8CoManager
{
    /// <summary>服务器连接页的虚构数据，经与实际相同的解析得到。</summary>
    public sealed partial class Sample : IDatabaseCommands, IAppServerCommands
    {
        public bool DedicatedLogin;
        public bool RightsMissing;
        public bool LoginRefused;
        public bool DatabaseChanged;
        public string SavedRevision = "sample";
        public string AppServerAddress = "192.0.2.20";
        public string AppServerRevision = "app-sample";
        public bool AppServerUnreachable;
        public bool AppServerDbFailed;
        public bool AppServerChanged;

        DatabaseConnection IDatabaseCommands.Show()
        {
            Check();
            return new DatabaseConnection
            {
                Dedicated = DedicatedLogin, User = DedicatedLogin ? "u8co_app" : null, Server = DedicatedLogin ? "192.0.2.21,14330" : "192.0.2.20",
                ServerSpecified = DedicatedLogin, Revision = DedicatedLogin ? SavedRevision : "none"
            };
        }

        public DatabaseReport Test(DatabaseLogin login)
        {
            Check();
            return DatabaseJson.Report(JsonMap.Parse(TestText()));
        }

        string TestText()
        {
            if (LoginRefused)
            {
                return "{\"ok\":false,\"databases\":[],\"error\":\"login_refused\",\"message\":\"数据库拒绝登录，请核对登录名、密码和登录状态\"}";
            }
            string writes = RightsMissing ? "\"state\":\"missing\",\"missing\":[\"INSERT\",\"UPDATE\",\"EXECUTE\"]" : "\"state\":\"ok\"";
            string end = RightsMissing ? "],\"ok\":false,\"error\":\"right_missing\",\"message\":\"登录成功，但缺少权限：UFDATA_801_2026、UFDATA_802_2026\"}"
                : "],\"ok\":true,\"message\":\"登录成功，需要的权限齐全\"}";
            return "{\"databases\":[{\"name\":\"UFSystem\",\"required\":true,\"state\":\"ok\"},{\"name\":\"UFDATA_801_2026\",\"required\":true," + writes + "},"
                + "{\"name\":\"UFDATA_802_2026\",\"required\":true," + writes + "},{\"name\":\"U8CoLedger\",\"required\":true,\"state\":\"ok\"}" + end;
        }

        public DatabaseSave Save(DatabaseLogin login, string revision, bool force)
        {
            Check();
            if (DatabaseChanged)
            {
                throw new ToolException("数据库连接设置刚被别处修改，请重新核对后再保存。", DatabaseJson.Conflict);
            }
            bool saved = !LoginRefused && (force || !RightsMissing);
            return new DatabaseSave { Saved = saved, Report = DatabaseJson.Report(JsonMap.Parse(TestText())) };
        }

        public void Clear(string revision)
        {
            Check();
        }

        public GrantScript Script(string user)
        {
            Check();
            string name = string.IsNullOrEmpty(user) ? "u8co_app" : user;
            return new GrantScript
            {
                FileName = "u8co-grant-" + name + ".sql",
                Text = "-- 在 U8 的 SQL Server 上执行，可以重复执行。\r\n-- 执行前把 <在此填写密码> 换成实际的密码。\r\n"
                    + "IF SUSER_ID(N'" + name + "') IS NULL\r\n    CREATE LOGIN [" + name + "] WITH PASSWORD = N'<在此填写密码>';\r\nGO\r\n"
                    + "USE [UFDATA_801_2026];\r\nIF USER_ID(N'" + name + "') IS NULL\r\n    CREATE USER [" + name + "] FOR LOGIN [" + name + "];\r\n"
                    + "ALTER ROLE db_datareader ADD MEMBER [" + name + "];\r\nALTER ROLE db_datawriter ADD MEMBER [" + name + "];\r\n"
                    + "GRANT EXECUTE TO [" + name + "];\r\nGO\r\n"
            };
        }

        public void SaveScript(string file, string script)
        {
            Check();
        }

        public string LogFolder()
        {
            return "C:\\ProgramData\\U8Co\\u8co\\logs";
        }

        AppServerConnection IAppServerCommands.Show()
        {
            Check();
            return new AppServerConnection
            {
                Server = AppServerAddress,
                Revision = AppServerRevision,
                DatabaseServerFollows = !DedicatedLogin
            };
        }

        public AppServerReport Test(AppServerTest request)
        {
            Check();
            return AppServerJson.Report(JsonMap.Parse(AppServerTestText(request)));
        }

        public AppServerSave Save(AppServerTest request, string revision)
        {
            Check();
            if (AppServerChanged)
            {
                throw new ToolException("U8 应用服务器设置已被其他会话修改，请重新核对后再保存。", AppServerJson.Conflict);
            }
            AppServerReport report = AppServerJson.Report(JsonMap.Parse(AppServerTestText(request)));
            if (!report.Ok)
            {
                return new AppServerSave { Saved = false, Report = report };
            }
            string next = (request.Server ?? "").Trim();
            bool changed = !string.Equals(next, AppServerAddress, System.StringComparison.Ordinal);
            if (changed)
            {
                AppServerAddress = next;
                AppServerRevision = "app-saved";
            }
            return new AppServerSave
            {
                Saved = true,
                RestartRequired = changed,
                DatabaseServerFollows = !DedicatedLogin,
                Report = report
            };
        }

        string AppServerTestText(AppServerTest request)
        {
            string server = string.IsNullOrEmpty(request.Server) ? AppServerAddress : request.Server.Trim();
            if (AppServerUnreachable)
            {
                return "{\"ok\":false,\"server\":\"" + server + "\",\"database_ok\":false,\"error\":\"server_unreachable\","
                    + "\"code\":\"server_unreachable\",\"message\":\"无法连接 " + server + "，请核对服务器地址和网络\"}";
            }
            if (AppServerDbFailed)
            {
                return "{\"ok\":false,\"server\":\"" + server + "\",\"operator\":\"op001\",\"operator_name\":\"张三\",\"database_ok\":false,"
                    + "\"error\":\"database_unreachable\",\"code\":\"database_unreachable\",\"message\":\"已登录 " + server + "，但无法打开账套数据库\"}";
            }
            return "{\"ok\":true,\"server\":\"" + server + "\",\"operator\":\"op001\",\"operator_name\":\"张三\",\"database_ok\":true,"
                + "\"message\":\"登录成功：op001 张三，账套数据库已连通\"}";
        }
    }
}
