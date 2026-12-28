using System;

namespace U8CoManager
{
    public static partial class SelfTest
    {
        static void ReadsAppServer()
        {
            AppServerConnection shown = AppServerJson.Connection(
                Parsed("{'ok':true,'server':'192.0.2.20','revision':'r1','database_server_follows':true}"));
            Same("192.0.2.20|r1|True", shown.Server + "|" + shown.Revision + "|" + shown.DatabaseServerFollows);

            AppServerReport good = AppServerJson.Report(
                Parsed("{'ok':true,'server':'192.0.2.20','operator':'op001','operator_name':'张三','database_ok':true,'message':'登录成功：op001 张三，账套数据库已连通'}"));
            Same("True|True|op001|张三|登录成功：op001 张三，账套数据库已连通",
                good.Ok + "|" + good.DatabaseOk + "|" + good.Operator + "|" + good.OperatorName + "|" + good.Summary);

            AppServerReport bad = AppServerJson.Report(
                Parsed("{'ok':false,'server':'192.0.2.99','database_ok':false,'error':'server_unreachable','code':'server_unreachable','message':'无法连接 192.0.2.99'}"));
            Same("False|False|server_unreachable|无法连接 192.0.2.99",
                bad.Ok + "|" + bad.DatabaseOk + "|" + bad.Error + "|" + bad.Summary);

            Same("bad_input 输入无效", Refusal(delegate
            {
                AppServerJson.Report(Parsed("{'ok':false,'code':'bad_input','message':'输入无效'}"));
            }));
        }

        static void ReadsAppServerSave()
        {
            AppServerSave saved = AppServerJson.Save(
                Parsed("{'ok':true,'server':'192.0.2.30','database_ok':true,'changed':true,'restart_required':true,'database_server_follows':true,'message':'通过'}"));
            Same("True|True|True|True", saved.Saved + "|" + saved.RestartRequired + "|" + saved.DatabaseServerFollows + "|" + saved.Report.Ok);

            AppServerSave unchanged = AppServerJson.Save(
                Parsed("{'ok':true,'server':'192.0.2.20','database_ok':true,'changed':false,'restart_required':false,'database_server_follows':false,'message':'通过'}"));
            Same("True|False|False", unchanged.Saved + "|" + unchanged.RestartRequired + "|" + unchanged.DatabaseServerFollows);

            AppServerSave failed = AppServerJson.Save(
                Parsed("{'ok':false,'server':'192.0.2.99','database_ok':false,'error':'server_unreachable','message':'无法连接'}"));
            Same("False|False|无法连接", failed.Saved + "|" + failed.Report.Ok + "|" + failed.Report.Summary);

            Same("conflict 已被修改", Refusal(delegate
            {
                AppServerJson.Save(Parsed("{'ok':false,'code':'conflict','message':'已被修改'}"));
            }));
        }

        static void BuildsAppServerArguments()
        {
            Installation place = new Installation { BridgeService = "u8co", BridgeRoot = "R" };
            Line("--app-server show --root R --json", Arguments.AppServer(place, "show"));
            Line("--app-server test --root R --json", Arguments.AppServer(place, "test"));
            Line("--app-server set --root R --json --expect r1", Arguments.SetAppServer(place, "r1"));
            Line("--app-server set --root R --json", Arguments.SetAppServer(place, null));

            JsonMap input = JsonMap.Parse(AppServerJson.Input(new AppServerTest
            {
                Server = " 192.0.2.20 ", Account = " 801 ", Year = " 2026 ", Operator = " op001 ", Password = " a b "
            }));
            Same("192.0.2.20|801|2026|op001| a b |False",
                input.Text("server") + "|" + input.Text("acc") + "|" + input.Text("year") + "|" + input.Text("operator")
                + "|" + input.Text("password") + "|" + input.Keys.Contains("date"));
            JsonMap dated = JsonMap.Parse(AppServerJson.Input(new AppServerTest
            {
                Server = "192.0.2.20", Account = "801", Year = "2026", Operator = "op001", Password = "p", Date = " 2026-01-15 "
            }));
            Same("2026-01-15", dated.Text("date"));
        }

        static void AppServerDialogClearsResultOnEdit()
        {
            Sample sample = new Sample();
            DatabaseViewModel page = DatabasePage(sample, new StepJobs());
            Same("服务器连接", page.Title);
            Same("192.0.2.20", page.AppServer);
            Same("True", page.ServerSource.Contains("随登录测试一并验证").ToString());

            page.ChangeAppServer.Execute(null);
            AppServerDialog dialog = (AppServerDialog)page.Shell.Dialog;
            Same("True", dialog.DatabaseServerFollows.ToString());
            dialog.Account = "801";
            dialog.Operator = "op001";
            dialog.Password = "p";
            dialog.Test.Execute(null);
            Same("Good", dialog.Level.ToString());

            dialog.Server = "192.0.2.30";
            Same("True", (dialog.Report == null).ToString());
            dialog.Test.Execute(null);
            dialog.Account = "802";
            Same("True", (dialog.Report == null).ToString());
            dialog.Test.Execute(null);
            dialog.Year = "2025";
            Same("True", (dialog.Report == null).ToString());
            dialog.Test.Execute(null);
            dialog.Operator = "op002";
            Same("True", (dialog.Report == null).ToString());
            dialog.Test.Execute(null);
            dialog.Password = "p2";
            Same("True", (dialog.Report == null).ToString());

            page.Shell.CloseDialog();
            Same(null, dialog.Password);
        }

        static void SavesAppServerAndOffersRestart()
        {
            Sample sample = new Sample();
            DatabaseViewModel page = DatabasePage(sample, new StepJobs());
            page.ChangeAppServer.Execute(null);
            AppServerDialog dialog = (AppServerDialog)page.Shell.Dialog;
            dialog.Server = "192.0.2.30";
            dialog.Account = "801";
            dialog.Operator = "op001";
            dialog.Password = "p";
            dialog.AcceptCommand.Execute(null);
            Same("192.0.2.30", page.AppServer);
            Same("重新启动 U8 连接服务", page.Shell.Dialog.Title);
            Same("True", page.Notice.Text.Contains("数据库服务器地址将随之更新").ToString());

            Sample conflictSample = new Sample { AppServerChanged = true };
            DatabaseViewModel conflictPage = DatabasePage(conflictSample, new StepJobs());
            conflictPage.ChangeAppServer.Execute(null);
            ((AppServerDialog)conflictPage.Shell.Dialog).AcceptCommand.Execute(null);
            Same("True|Bad", (conflictPage.Shell.Dialog == null) + "|" + conflictPage.Notice.Level);
        }
    }
}
