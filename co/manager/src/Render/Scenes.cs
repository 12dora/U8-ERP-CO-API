using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>要画的一个画面：文件名开头和准备好的主窗口数据。</summary>
    public sealed class Scene
    {
        public string Name { get; set; }
        public Func<ShellViewModel> Build { get; set; }

        /// <summary>画滚动到底部的样子。</summary>
        public bool Bottom { get; set; }
    }

    public static class Scenes
    {
        const int Overview = 0;
        const int Keys = 1;
        public const int Oidc = 2;
        const int Access = 3;
        public const int Policy = 4;
        public const int Usage = 5;
        public const int Diagnostics = 6;
        public const int Database = 7;

        public static List<Scene> All()
        {
            List<Scene> list = new List<Scene>();
            OverviewScenes(list);
            ConnectionScenes.Add(list);
            KeyScenes(list);
            KeyDialogs(list);
            OidcScenes.Add(list);
            AccessScenes(list);
            AccessDialogScenes(list);
            PolicyScenes.Add(list);
            UsageScenes.Add(list);
            DiagnosticScenes(list);
            MaintenanceScenes.Add(list);
            DatabaseScenes.Add(list);
            GuideScenes.Add(list);
            EventsScenes.Add(list);
            return list;
        }

        public static void Add(List<Scene> list, string name, int page, Sample sample, Action<ShellViewModel, SampleJobs> then)
        {
            list.Add(new Scene
            {
                Name = name,
                Build = delegate
                {
                    SampleJobs jobs = new SampleJobs();
                    ShellViewModel shell = new ShellViewModel(sample, jobs, new SampleDesktop());
                    shell.Page = shell.Pages[page];
                    if (then != null)
                    {
                        then(shell, jobs);
                    }
                    return shell;
                }
            });
        }

        public static void AddBottom(List<Scene> list, string name, int page, Sample sample)
        {
            Add(list, name, page, sample, null);
            list[list.Count - 1].Bottom = true;
        }

        // 打开页面之前就停住，画「正在读取」。
        public static void AddLoading(List<Scene> list, string name, int page)
        {
            list.Add(new Scene
            {
                Name = name,
                Build = delegate
                {
                    ShellViewModel shell = new ShellViewModel(new Sample(), new SampleJobs { Hold = true }, new SampleDesktop());
                    shell.Page = shell.Pages[page];
                    return shell;
                }
            });
        }

        static void OverviewScenes(List<Scene> list)
        {
            Add(list, "overview-normal", Overview, new Sample(), null);
            Add(list, "overview-stopped", Overview, new Sample { BridgeStopped = true, StartError = "config.json 的 allowedClients 不是有效的 IP 地址。" }, null);
            Add(list, "overview-unhealthy", Overview, new Sample { BridgeSick = true, Empty = true }, null);
            Add(list, "overview-busy", Overview, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                jobs.Hold = true;
                Service(shell, 0).Restart.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
                for (int i = 0; i < 12; i++)
                {
                    shell.Tick();
                }
            });
            Add(list, "overview-done", Overview, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Service(shell, 0).Restart.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Add(list, "overview-bridge-only", Overview, new Sample { Api = false, Empty = true }, null);
            Add(list, "overview-api-only", Overview, new Sample { Bridge = false }, null);
            Add(list, "overview-requirement", Overview, new Sample { LacksFramework = true, BridgeStopped = true }, null);
            Add(list, "overview-paused", Overview, new Sample { PausedAll = true }, null);
            Add(list, "overview-several", Overview, new Sample { Several = true }, null);
            Add(list, "overview-none", Overview, new Sample { NoInstallation = true }, null);
            Add(list, "overview-error", Overview, new Sample { Fail = "没有读取服务状态的权限。请以管理员身份运行本工具。" }, null);
            AddLoading(list, "overview-loading", Overview);
            Add(list, "dialog-stop", Overview, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Service(shell, 0).Stop.Execute(null); });
        }

        static ServiceRow Service(ShellViewModel shell, int index)
        {
            return ((OverviewViewModel)shell.Pages[Overview]).Services[index];
        }

        static void KeyScenes(List<Scene> list)
        {
            Add(list, "keys-normal", Keys, new Sample(), null);
            Add(list, "keys-no-usage", Keys, new Sample { StatsOff = true }, null);
            Add(list, "keys-empty", Keys, new Sample { Empty = true }, null);
            Add(list, "keys-error", Keys, new Sample { Fail = "密钥文件正在被其他程序使用，请稍后重试。" }, null);
            Add(list, "keys-bridge-only", Keys, new Sample { Api = false }, null);
            AddLoading(list, "keys-loading", Keys);
            Add(list, "keys-done", Keys, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Row(shell, 2).Toggle.Execute(null);
            });
        }

        static void KeyDialogs(List<Scene> list)
        {
            Add(list, "dialog-create", Keys, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Create(shell); });
            Add(list, "dialog-create-more", Keys, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                CreateKeyDialog dialog = Create(shell);
                dialog.Request.Name = "app-a";
                dialog.Request.Write = true;
                dialog.Request.Accounts = "801,802";
                dialog.More = true;
            });
            Add(list, "dialog-create-error", Keys, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                CreateKeyDialog dialog = Create(shell);
                dialog.Request.Name = "示例应用";
                dialog.AcceptCommand.Execute(null);
            });
            Add(list, "dialog-token", Keys, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                shell.Open(new TokenDialog(shell, new Sample().Token("app-a")));
            });
            Add(list, "dialog-rotate", Keys, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 1).Rotate.Execute(null); });
            Add(list, "dialog-disable", Keys, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 0).Toggle.Execute(null); });
            Add(list, "dialog-delete", Keys, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 0).Delete.Execute(null); });
        }

        static KeyRow Row(ShellViewModel shell, int index)
        {
            return ((KeysViewModel)shell.Pages[Keys]).Keys[index];
        }

        static CreateKeyDialog Create(ShellViewModel shell)
        {
            ((KeysViewModel)shell.Pages[Keys]).Create.Execute(null);
            return (CreateKeyDialog)shell.Dialog;
        }

        static void AccessScenes(List<Scene> list)
        {
            Add(list, "access-normal", Access, new Sample(), null);
            Add(list, "access-local", Access, new Sample { Network = false }, null);
            Add(list, "access-empty", Access, new Sample { Empty = true }, null);
            Add(list, "access-bridge-only", Access, new Sample { Api = false }, null);
            Add(list, "access-api-only", Access, new Sample { Bridge = false }, null);
            Add(list, "access-error", Access, new Sample { Fail = "config.json 不是有效的 JSON，请先修复该文件。" }, null);
            AddLoading(list, "access-loading", Access);
            Add(list, "access-changed", Access, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell); });
            Add(list, "dialog-save-access", Access, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell).Save.Execute(null); });
            Add(list, "dialog-add-account", Access, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                ((AccessViewModel)shell.Page).AddAccount.Execute(null);
            });
            Add(list, "dialog-add-client", Access, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                ((AccessViewModel)shell.Page).ApiClients.Add.Execute(null);
            });
            Sample failing = new Sample();
            Add(list, "access-save-failed", Access, failing, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Edit(shell).Save.Execute(null);
                failing.Fail = "192.0.2.300 不是有效的 IP 地址。设置没有改动。";
                shell.Dialog.AcceptCommand.Execute(null);
                failing.Fail = null;
            });
        }

        static void AccessDialogScenes(List<Scene> list)
        {
            Add(list, "access-no-certificate", Access, new Sample { NoCertificate = true }, null);
            Add(list, "dialog-certificate", Access, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Certificate(shell); });
            Add(list, "dialog-certificate-read", Access, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Certificate(shell).AcceptCommand.Execute(null);
            });
            Sample failing = new Sample();
            Add(list, "dialog-certificate-error", Access, failing, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                failing.Fail = "证书密码不正确，或文件不是 PFX 证书。";
                Certificate(shell).AcceptCommand.Execute(null);
                failing.Fail = null;
            });
            Add(list, "dialog-connection", Access, new Sample { Api = false }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                ((AccessViewModel)shell.Page).ExportConnection.Execute(null);
            });
            Add(list, "access-connection-done", Access, new Sample { Api = false }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                ((AccessViewModel)shell.Page).Export(new ConnectionRequest { Client = "192.0.2.10", File = "C:\\Temp\\u8co.u8co-connect" });
            });
        }

        static CertificateDialog Certificate(ShellViewModel shell)
        {
            ((AccessViewModel)shell.Page).ImportCertificate.Execute(null);
            CertificateDialog dialog = (CertificateDialog)shell.Dialog;
            dialog.File = "C:\\Temp\\server.pfx";
            return dialog;
        }

        static AccessViewModel Edit(ShellViewModel shell)
        {
            AccessViewModel page = (AccessViewModel)shell.Page;
            page.Accounts[1].Mode = 1;
            page.PutAccount(new AccountAccess { Account = "803", ReadOnly = true });
            page.ApiClients.Put("192.0.2.12");
            return page;
        }

        static void DiagnosticScenes(List<Scene> list)
        {
            Add(list, "diagnostics-normal", Diagnostics, new Sample(), null);
            Add(list, "diagnostics-good", Diagnostics, new Sample { Checks = Level.Good }, RunAll);
            Add(list, "diagnostics-warn", Diagnostics, new Sample(), RunAll);
            Add(list, "diagnostics-bad", Diagnostics, new Sample { Checks = Level.Bad }, RunAll);
            Add(list, "diagnostics-api-only", Diagnostics, new Sample { Bridge = false }, null);
            Add(list, "diagnostics-running", Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                jobs.Hold = true;
                RunAll(shell, jobs);
            });
            Add(list, "diagnostics-exported", Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PageViewModel.Forget(((DiagnosticsViewModel)shell.Page).ExportTo("C:\\Temp\\u8co-diagnose-20260115-1045.zip"));
            });
            Add(list, "diagnostics-compat-report", Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PageViewModel.Forget(((DiagnosticsViewModel)shell.Page).ExportCompat("C:\\Temp\\u8co-compat-report-20260115-1045.json"));
            });
            Add(list, "dialog-login", Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Login(shell); });
            Add(list, "dialog-login-ok", Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Login(shell).AcceptCommand.Execute(null); });
            Add(list, "dialog-login-running", Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                jobs.Hold = true;
                Login(shell).AcceptCommand.Execute(null);
            });
            Sample failing = new Sample();
            Add(list, "dialog-login-failed", Diagnostics, failing, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                failing.Fail = "登录失败：操作员或密码不正确。";
                Login(shell).AcceptCommand.Execute(null);
                failing.Fail = null;
            });
        }

        static void RunAll(ShellViewModel shell, SampleJobs jobs)
        {
            ((DiagnosticsViewModel)shell.Page).RunAll.Execute(null);
        }

        static LoginDialog Login(ShellViewModel shell)
        {
            ((DiagnosticsViewModel)shell.Page).Login.Execute(null);
            LoginDialog dialog = (LoginDialog)shell.Dialog;
            dialog.Request.Account = "801";
            dialog.Request.Year = "2026";
            dialog.Request.Date = "2026-01-15";
            dialog.Request.Operator = "op001";
            return dialog;
        }
    }
}
