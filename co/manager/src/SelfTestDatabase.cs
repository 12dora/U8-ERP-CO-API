using System;

namespace U8CoManager
{
    public static partial class SelfTest
    {
        static JsonMap Parsed(string text)
        {
            return JsonMap.Parse(text.Replace('\'', '"'));
        }

        static string Refusal(Action work)
        {
            try
            {
                work();
                return "通过";
            }
            catch (ToolException ex)
            {
                return ex.Code + " " + ex.Message;
            }
        }

        static void ReadsDatabase()
        {
            DatabaseConnection shown = DatabaseJson.Connection(Parsed("{'ok':true,'mode':'dedicated','user':'u8co_app','server':'S','accounts':['801'],'revision':'r1'}"));
            Same("True|u8co_app|S|r1", shown.Dedicated + "|" + shown.User + "|" + shown.Server + "|" + shown.Revision);
            Same("False", DatabaseJson.Connection(Parsed("{'ok':true,'mode':'u8','user':null,'revision':'none'}")).Dedicated.ToString());
            Same("False True False", shown.ServerSpecified + " " + DatabaseJson.Connection(Parsed("{'ok':true,'server_source':'file'}")).ServerSpecified
                + " " + DatabaseJson.Connection(Parsed("{'ok':true,'server_source':'u8'}")).ServerSpecified);

            DatabaseReport report = DatabaseJson.Report(Parsed("{'ok':false,'error':'right_missing','message':'缺权限','databases':["
                + "{'name':'UFDATA_801_2026','required':true,'state':'missing','missing':['EXECUTE','SELECT']},"
                + "{'name':'UFSystem','required':true,'state':'ok','missing':[],'optional_missing':['DELETE']},"
                + "{'name':'U8CoLedger','required':false,'state':'unreachable'}]}"));
            Same("False|缺权限|True", report.Ok + "|" + report.Summary + "|" + report.Forceable);
            Same("Bad 缺少权限 缺少 EXECUTE、SELECT", Row(report.Databases[0]));
            Same("Good 正常 可选权限未授予 DELETE", Row(report.Databases[1]));
            Same("Warn 无法访问 非必需", Row(report.Databases[2]));
            string forceable = "";
            foreach (string error in new string[] { "database_unreachable", "login_refused", "server_unreachable" })
            {
                forceable += DatabaseJson.Report(Parsed("{'ok':false,'error':'" + error + "','databases':[]}")).Forceable + " ";
            }
            Same("True False False ", forceable);
            Same("bad_request 参数不对", Refusal(delegate { DatabaseJson.Report(Parsed("{'ok':false,'code':'bad_request','message':'参数不对'}")); }));
        }

        static string Row(DatabaseState state)
        {
            return state.Level + " " + state.StateText + " " + state.Detail;
        }

        static void ReadsDatabaseSave()
        {
            const string databases = "'error':'right_missing','databases':[{'name':'UFSystem','required':true,'state':'missing'}]";
            DatabaseSave saved = DatabaseJson.Save(Parsed("{'ok':true,'restart_required':true}"));
            Same("True|True", saved.Saved + "|" + (saved.Report == null));
            DatabaseSave forced = DatabaseJson.Save(Parsed("{'ok':true,'restart_required':true," + databases + "}"));
            Same("True|False", forced.Saved + "|" + forced.Report.Ok);
            DatabaseSave kept = DatabaseJson.Save(Parsed("{'ok':false," + databases + "}"));
            Same("False|True", kept.Saved + "|" + kept.Report.Forceable);
            Same("conflict 已修改", Refusal(delegate { DatabaseJson.Save(Parsed("{'ok':false,'code':'conflict','message':'已修改'}")); }));
            GrantScript script = DatabaseJson.Script(Parsed("{'ok':true,'script':'a\\nb\\r\\n','file_name':'u8co-grant-u8co_app.sql'}"));
            Same("a\r\nb\r\n|u8co-grant-u8co_app.sql", script.Text + "|" + script.FileName);
        }

        static void BuildsDatabaseArguments()
        {
            Installation place = new Installation { BridgeService = "u8co", BridgeRoot = "R" };
            Line("--database show --root R --json", Arguments.Database(place, "show"));
            Line("--database set --root R --json --expect none", Arguments.ChangeDatabase(place, "set", "none", false));
            Line("--database set --root R --json --expect r1 --force", Arguments.ChangeDatabase(place, "set", "r1", true));
            Line("--database clear --root R --json --expect r1", Arguments.ChangeDatabase(place, "clear", "r1", false));
            Line("--database script --root R --json --user u8co_app", Arguments.GrantScript(place, " u8co_app "));
            Line("--database script --root R --json", Arguments.GrantScript(place, null));
            Same(null, DatabaseJson.Input(null));
            JsonMap input = JsonMap.Parse(DatabaseJson.Input(new DatabaseLogin { User = " u8co_app ", Password = " a\"b\\c " }));
            Same("u8co_app| a\"b\\c ", input.Text("user") + "|" + input.Text("password"));
            Same("False", input.Keys.Contains("server").ToString());
            Same("192.0.2.10,14330", JsonMap.Parse(DatabaseJson.Input(new DatabaseLogin { User = "u8co_app", Server = " 192.0.2.10,14330 " })).Text("server"));
            Same("False", JsonMap.Parse(DatabaseJson.Input(new DatabaseLogin { User = "u8co_app", Server = "  " })).Keys.Contains("server").ToString());
        }

        static void FindsBridgeWithoutRoot()
        {
            InstallationList list = new InstallationList();
            list.Add("my-u8co", "\"C:\\x\\u8co-bridge.exe\" --service-name my-u8co");
            list.Add("lone-api", "\"C:\\x\\u8co-api-service.exe\"");
            Same("my-u8co+", Show(list));
            Same(InstallationList.DefaultBridgeRoot(), list.Pair()[0].BridgeRoot);
            Same("True", InstallationList.DefaultBridgeRoot().EndsWith("U8Co\\u8co", StringComparison.Ordinal).ToString());
        }

        static void ReadsRootSwitchInAnyCase()
        {
            InstallationList list = new InstallationList();
            list.Add("upper", "\"C:\\x\\u8co-bridge.exe\" --ROOT \"D:\\data\"");
            list.Add("dangling", "\"C:\\x\\u8co-bridge.exe\" --root");
            Same("upper+", Show(list));
            Same("D:\\data", list.Pair()[0].BridgeRoot);
        }

        static void KeepsTestForItsSettings()
        {
            DatabaseConnection asked = new DatabaseConnection { Revision = "r1", Server = "S" };
            DatabaseTest test = new DatabaseTest(new DatabaseReport(), asked, DateTime.Now);
            Same("True False False False", test.For(asked) + " " + test.For(new DatabaseConnection { Revision = "r2", Server = "S" })
                + " " + test.For(new DatabaseConnection { Revision = "r1", Server = "T" }) + " " + test.For(null));
            DatabaseReport other = DatabaseJson.Report(Parsed("{'ok':true,'server':'T','databases':[]}"));
            Same("False", new DatabaseTest(other, asked, DateTime.Now).For(asked).ToString());
        }

        static void FindsLogFolders()
        {
            Same("C:\\r\\logs|C:\\r\\logs|C:\\r\\audit|C:\\r\\logs", LogFolders.Bridge("C:\\r", null) + "|" + LogFolders.Bridge("C:\\r\\", Parsed("{}")) + "|"
                + LogFolders.Bridge("C:\\r", Parsed("{'auditLog':'C:\\\\r\\\\audit'}")) + "|" + LogFolders.Bridge("C:\\r", Parsed("{'auditLog':'D:\\\\other'}")));
            Same("C:\\a\\logs", LogFolders.Service("C:\\a"));
        }
    }
}
