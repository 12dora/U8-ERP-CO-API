using System;
using System.Collections.Generic;

namespace U8CoManager
{
    public static class DatabaseScenes
    {
        public static void Add(List<Scene> list)
        {
            Pages(list);
            Dialogs(list);
        }

        static DatabaseViewModel Page(ShellViewModel shell)
        {
            return (DatabaseViewModel)shell.Page;
        }

        static void Scene(List<Scene> list, string name, Sample sample, Action<ShellViewModel, SampleJobs> then)
        {
            Scenes.Add<DatabaseViewModel>(list, name, sample, then);
        }

        static void Pages(List<Scene> list)
        {
            Scene(list, "database-u8", new Sample(), null);
            Scene(list, "database-dedicated", new Sample { DedicatedLogin = true }, null);
            Scene(list, "database-tested", new Sample { DedicatedLogin = true }, Test);
            Scene(list, "database-missing", new Sample { DedicatedLogin = true, RightsMissing = true }, Test);
            Scene(list, "database-testing", new Sample { DedicatedLogin = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                jobs.Hold = true;
                Test(shell, jobs);
            });
            Scene(list, "database-error", new Sample { Fail = "sql.json 只能由 SYSTEM 和管理员读取，请先修正该文件的权限。" }, null);
            Scenes.AddLoading<DatabaseViewModel>(list, "database-loading");
        }

        static void Test(ShellViewModel shell, SampleJobs jobs)
        {
            Page(shell).Test.Execute(null);
        }

        static void Dialogs(List<Scene> list)
        {
            Scene(list, "dialog-database", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Login(shell); });
            Scene(list, "dialog-database-tested", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Login(shell).Test.Execute(null); });
            Scene(list, "dialog-database-missing", new Sample { RightsMissing = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Login(shell).AcceptCommand.Execute(null);
            });
            Scene(list, "dialog-database-refused", new Sample { LoginRefused = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Login(shell).AcceptCommand.Execute(null);
            });
            Scene(list, "dialog-database-restart", new Sample { DedicatedLogin = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Login(shell).AcceptCommand.Execute(null);
            });
            Scene(list, "database-restart-later", new Sample { DedicatedLogin = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Login(shell).AcceptCommand.Execute(null);
                shell.Dialog.CancelCommand.Execute(null);
            });
            Scene(list, "database-changed", new Sample { DatabaseChanged = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Login(shell).AcceptCommand.Execute(null);
            });
            Scene(list, "dialog-database-restore", new Sample { DedicatedLogin = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).Restore.Execute(null);
            });
            Script(list);
            AppServerDialogs(list);
        }

        static void AppServerDialogs(List<Scene> list)
        {
            Scene(list, "dialog-app-server", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { AppServer(shell, "192.0.2.20"); });
            Scene(list, "dialog-app-server-independent", new Sample { DedicatedLogin = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                AppServer(shell, "192.0.2.20");
            });
            Scene(list, "dialog-app-server-tested", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                AppServer(shell, "192.0.2.20").Test.Execute(null);
            });
            Scene(list, "dialog-app-server-failed", new Sample { AppServerUnreachable = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                AppServer(shell, "192.0.2.99").AcceptCommand.Execute(null);
            });
            Scene(list, "dialog-app-server-db-failed", new Sample { AppServerDbFailed = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                AppServer(shell, "192.0.2.20").Test.Execute(null);
            });
            Scene(list, "dialog-app-server-restart", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                AppServer(shell, "192.0.2.30").AcceptCommand.Execute(null);
            });
            Scene(list, "app-server-changed", new Sample { AppServerChanged = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                AppServer(shell, "192.0.2.30").AcceptCommand.Execute(null);
            });
        }

        static AppServerDialog AppServer(ShellViewModel shell, string server)
        {
            Page(shell).ChangeAppServer.Execute(null);
            AppServerDialog dialog = (AppServerDialog)shell.Dialog;
            dialog.Server = server;
            dialog.Account = "801";
            dialog.Year = "2026";
            dialog.Operator = "op001";
            dialog.Password = "示例";
            return dialog;
        }

        static void Script(List<Scene> list)
        {
            Scene(list, "dialog-database-script", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Page(shell).Script.Execute(null); });
            Scene(list, "dialog-database-script-running", new Sample { DedicatedLogin = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).Script.Execute(null);
                jobs.Hold = true;
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Scene(list, "dialog-database-script-done", new Sample { DedicatedLogin = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).Script.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
            });
        }

        static DatabaseLoginDialog Login(ShellViewModel shell)
        {
            Page(shell).UseLogin.Execute(null);
            DatabaseLoginDialog dialog = (DatabaseLoginDialog)shell.Dialog;
            dialog.User = "u8co_app";
            dialog.Password = "示例";
            return dialog;
        }
    }
}
