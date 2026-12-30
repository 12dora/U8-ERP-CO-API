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
            LinuxConnectScenes.Add(list);
            PolicyScenes.Add(list);
            UsageScenes.Add(list);
            DiagnosticScenes(list);
            MaintenanceScenes.Add(list);
            DatabaseScenes.Add(list);
            GuideScenes.Add(list);
            EventsScenes.Add(list);
            return list;
        }

        /// <summary>按视图模型类型查找导航中的页面；不存在时直接失败，避免画错页。</summary>
        public static T Page<T>(ShellViewModel shell) where T : PageViewModel
        {
            T found = (T)Array.Find(shell.Pages, delegate(PageViewModel x) { return x is T; });
            if (found == null)
            {
                throw new InvalidOperationException("页面不在当前安装的导航中：" + typeof(T).Name);
            }
            return found;
        }

        public static void Add<T>(List<Scene> list, string name, Sample sample, Action<ShellViewModel, SampleJobs> then) where T : PageViewModel
        {
            list.Add(new Scene
            {
                Name = name,
                Build = delegate
                {
                    SampleJobs jobs = new SampleJobs();
                    ShellViewModel shell = new ShellViewModel(sample, jobs, new SampleDesktop());
                    shell.Page = Page<T>(shell);
                    if (then != null)
                    {
                        then(shell, jobs);
                    }
                    return shell;
                }
            });
        }

        public static void AddBottom<T>(List<Scene> list, string name, Sample sample) where T : PageViewModel
        {
            Add<T>(list, name, sample, null);
            list[list.Count - 1].Bottom = true;
        }

        // 打开页面之前就停住，画「正在读取」。
        public static void AddLoading<T>(List<Scene> list, string name) where T : PageViewModel
        {
            list.Add(new Scene
            {
                Name = name,
                Build = delegate
                {
                    ShellViewModel shell = new ShellViewModel(new Sample(), new SampleJobs { Hold = true }, new SampleDesktop());
                    shell.Page = Page<T>(shell);
                    return shell;
                }
            });
        }

        static void OverviewScenes(List<Scene> list)
        {
            Add<OverviewViewModel>(list, "overview-normal", new Sample(), null);
            Add<OverviewViewModel>(list, "overview-stopped", new Sample { BridgeStopped = true, StartError = "config.json 的 allowedClients 不是有效的 IP 地址。" }, null);
            Add<OverviewViewModel>(list, "overview-unhealthy", new Sample { BridgeSick = true, Empty = true }, null);
            Add<OverviewViewModel>(list, "overview-busy", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                jobs.Hold = true;
                Service(shell, 0).Restart.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
                for (int i = 0; i < 12; i++)
                {
                    shell.Tick();
                }
            });
            Add<OverviewViewModel>(list, "overview-done", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Service(shell, 0).Restart.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Add<OverviewViewModel>(list, "overview-bridge-only", new Sample { Api = false, Events = false, Empty = true }, null);
            Add<OverviewViewModel>(list, "overview-api-only", new Sample { Bridge = false, Events = false }, null);
            Add<OverviewViewModel>(list, "overview-requirement", new Sample { LacksFramework = true, BridgeStopped = true }, null);
            Add<OverviewViewModel>(list, "overview-paused", new Sample { PausedAll = true }, null);
            Add<OverviewViewModel>(list, "overview-several", new Sample { Several = true }, null);
            Add<OverviewViewModel>(list, "overview-none", new Sample { NoInstallation = true }, null);
            Add<OverviewViewModel>(list, "overview-error", new Sample { Fail = "没有读取服务状态的权限。请以管理员身份运行本工具。" }, null);
            AddLoading<OverviewViewModel>(list, "overview-loading");
            Add<OverviewViewModel>(list, "dialog-stop", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Service(shell, 0).Stop.Execute(null); });
        }

        static ServiceRow Service(ShellViewModel shell, int index)
        {
            return Page<OverviewViewModel>(shell).Services[index];
        }

        static void KeyScenes(List<Scene> list)
        {
            Add<KeysViewModel>(list, "keys-normal", new Sample(), null);
            Add<KeysViewModel>(list, "keys-no-usage", new Sample { StatsOff = true }, null);
            Add<KeysViewModel>(list, "keys-empty", new Sample { Empty = true }, null);
            Add<KeysViewModel>(list, "keys-error", new Sample { Fail = "密钥文件正在被其他程序使用，请稍后重试。" }, null);
            Add<KeysViewModel>(list, "keys-bridge-only", new Sample { Api = false, Events = false }, null);
            AddLoading<KeysViewModel>(list, "keys-loading");
            Add<KeysViewModel>(list, "keys-done", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Row(shell, 2).Toggle.Execute(null);
            });
        }

        static void KeyDialogs(List<Scene> list)
        {
            Add<KeysViewModel>(list, "dialog-create", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Create(shell); });
            Add<KeysViewModel>(list, "dialog-create-more", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                CreateKeyDialog dialog = Create(shell);
                dialog.Request.Name = "app-a";
                dialog.Request.Write = true;
                dialog.Request.Accounts = "801,802";
                dialog.More = true;
            });
            Add<KeysViewModel>(list, "dialog-create-error", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                CreateKeyDialog dialog = Create(shell);
                dialog.Request.Name = "示例应用";
                dialog.AcceptCommand.Execute(null);
            });
            Add<KeysViewModel>(list, "dialog-token", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                shell.Open(new TokenDialog(shell, new Sample().Token("app-a")));
            });
            Add<KeysViewModel>(list, "dialog-rotate", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 1).Rotate.Execute(null); });
            Add<KeysViewModel>(list, "dialog-disable", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 0).Toggle.Execute(null); });
            Add<KeysViewModel>(list, "dialog-delete", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 0).Delete.Execute(null); });
        }

        static KeyRow Row(ShellViewModel shell, int index)
        {
            return Page<KeysViewModel>(shell).Keys[index];
        }

        static CreateKeyDialog Create(ShellViewModel shell)
        {
            Page<KeysViewModel>(shell).Create.Execute(null);
            return (CreateKeyDialog)shell.Dialog;
        }

        static void AccessScenes(List<Scene> list)
        {
            Add<AccessViewModel>(list, "access-normal", new Sample(), null);
            Add<AccessViewModel>(list, "access-no-names", new Sample { NoAccountNames = true }, null);
            Add<AccessViewModel>(list, "access-long-name", new Sample { LongAccountName = true }, null);
            Add<AccessViewModel>(list, "access-local", new Sample { Network = false }, null);
            Add<AccessViewModel>(list, "access-empty", new Sample { Empty = true }, null);
            Add<AccessViewModel>(list, "access-bridge-only", new Sample { Api = false, Events = false }, null);
            Add<AccessViewModel>(list, "access-api-only", new Sample { Bridge = false, Events = false }, null);
            Add<AccessViewModel>(list, "access-error", new Sample { Fail = "config.json 不是有效的 JSON，请先修复该文件。" }, null);
            AddLoading<AccessViewModel>(list, "access-loading");
            Add<AccessViewModel>(list, "access-changed", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell); });
            Add<AccessViewModel>(list, "dialog-save-access", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell).Save.Execute(null); });
            Add<AccessViewModel>(list, "dialog-add-account", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                ((AccessViewModel)shell.Page).AddAccount.Execute(null);
            });
            Add<AccessViewModel>(list, "dialog-add-client", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                ((AccessViewModel)shell.Page).ApiClients.Add.Execute(null);
            });
            Sample failing = new Sample();
            Add<AccessViewModel>(list, "access-save-failed", failing, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Edit(shell).Save.Execute(null);
                failing.Fail = "192.0.2.300 不是有效的 IP 地址。设置没有改动。";
                shell.Dialog.AcceptCommand.Execute(null);
                failing.Fail = null;
            });
        }

        static void AccessDialogScenes(List<Scene> list)
        {
            Add<AccessViewModel>(list, "access-no-certificate", new Sample { NoCertificate = true }, null);
            Add<AccessViewModel>(list, "dialog-certificate", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Certificate(shell); });
            Add<AccessViewModel>(list, "dialog-certificate-read", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Certificate(shell).AcceptCommand.Execute(null);
            });
            Sample failing = new Sample();
            Add<AccessViewModel>(list, "dialog-certificate-error", failing, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                failing.Fail = "证书密码不正确，或文件不是 PFX 证书。";
                Certificate(shell).AcceptCommand.Execute(null);
                failing.Fail = null;
            });
            Add<AccessViewModel>(list, "dialog-connection", new Sample { Api = false, Events = false }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                ((AccessViewModel)shell.Page).ExportConnection.Execute(null);
            });
            Add<AccessViewModel>(list, "access-connection-done", new Sample { Api = false, Events = false }, delegate(ShellViewModel shell, SampleJobs jobs)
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
            Add<DiagnosticsViewModel>(list, "diagnostics-normal", new Sample(), null);
            Add<DiagnosticsViewModel>(list, "diagnostics-good", new Sample { Checks = Level.Good }, RunAll);
            Add<DiagnosticsViewModel>(list, "diagnostics-warn", new Sample(), RunAll);
            Add<DiagnosticsViewModel>(list, "diagnostics-bad", new Sample { Checks = Level.Bad }, RunAll);
            Add<DiagnosticsViewModel>(list, "diagnostics-api-only", new Sample { Bridge = false, Events = false }, null);
            Add<DiagnosticsViewModel>(list, "diagnostics-running", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                jobs.Hold = true;
                RunAll(shell, jobs);
            });
            Add<DiagnosticsViewModel>(list, "diagnostics-exported", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PageViewModel.Forget(((DiagnosticsViewModel)shell.Page).ExportTo("C:\\Temp\\u8co-diagnose-20260115-1045.zip"));
            });
            Add<DiagnosticsViewModel>(list, "diagnostics-compat-report", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PageViewModel.Forget(((DiagnosticsViewModel)shell.Page).ExportCompat("C:\\Temp\\u8co-compat-report-20260115-1045.json"));
            });
            Add<DiagnosticsViewModel>(list, "dialog-login", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Login(shell); });
            Add<DiagnosticsViewModel>(list, "dialog-login-ok", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Login(shell).AcceptCommand.Execute(null); });
            Add<DiagnosticsViewModel>(list, "dialog-login-running", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                jobs.Hold = true;
                Login(shell).AcceptCommand.Execute(null);
            });
            Sample failing = new Sample();
            Add<DiagnosticsViewModel>(list, "dialog-login-failed", failing, delegate(ShellViewModel shell, SampleJobs jobs)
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
