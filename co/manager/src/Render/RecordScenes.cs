using System;
using System.Collections.Generic;

namespace U8CoManager
{
    public static class UsageScenes
    {
        public static void Add(List<Scene> list)
        {
            Scenes.Add<UsageViewModel>(list, "usage-normal", new Sample(), null);
            Scenes.AddBottom<UsageViewModel>(list, "usage-bottom", new Sample());
            Scenes.Add<UsageViewModel>(list, "usage-no-failures", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                ((UsageViewModel)shell.Page).Rows[1].Select.Execute(null);
            });
            Scenes.Add<UsageViewModel>(list, "usage-off", new Sample { StatsOff = true }, null);
            Scenes.Add<UsageViewModel>(list, "usage-empty", new Sample { Empty = true }, null);
            Scenes.Add<UsageViewModel>(list, "usage-bridge-only", new Sample { Api = false, Events = false }, null);
            Scenes.Add<UsageViewModel>(list, "usage-error", new Sample { Fail = "统计文件正在被其他程序使用，请稍后重试。" }, null);
            Scenes.AddLoading<UsageViewModel>(list, "usage-loading");
        }
    }

    public static class MaintenanceScenes
    {
        const int Changes = 3;

        public static void Add(List<Scene> list)
        {
            Scenes.Add<DiagnosticsViewModel>(list, "diagnostics-changes", new Sample { Changed = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Run(shell); });
            Scenes.Add<DiagnosticsViewModel>(list, "diagnostics-no-baseline", new Sample { NoBaseline = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Run(shell); });
            Scenes.Add<DiagnosticsViewModel>(list, "diagnostics-changes-accepted", new Sample { Changed = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Run(shell).Action.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Scenes.Add<DiagnosticsViewModel>(list, "dialog-accept-changes", new Sample { Changed = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Run(shell).Action.Execute(null);
            });
            Scenes.Add<DiagnosticsViewModel>(list, "dialog-rotate-secret", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Page(shell).RotateSecret.Execute(null); });
            Scenes.Add<DiagnosticsViewModel>(list, "dialog-rotate-secret-bridge", new Sample { Api = false, Events = false }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).RotateSecret.Execute(null);
            });
            Scenes.Add<DiagnosticsViewModel>(list, "diagnostics-rotated-warning", new Sample { SkipsEvents = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).RotateSecret.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Scenes.AddBottom<DiagnosticsViewModel>(list, "diagnostics-bottom", new Sample());
            Backups(list);
        }

        static void Backups(List<Scene> list)
        {
            Scenes.Add<DiagnosticsViewModel>(list, "dialog-backup", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Page(shell).Backup.Execute(null); });
            Scenes.Add<DiagnosticsViewModel>(list, "dialog-backup-error", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).Backup.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Scenes.Add<DiagnosticsViewModel>(list, "diagnostics-backup-done", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PageViewModel.Forget(Page(shell).BackupTo("C:\\Temp\\u8co-20260115-1045.u8co-backup", "x"));
            });
            Scenes.Add<DiagnosticsViewModel>(list, "dialog-restore", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Page(shell).Restore.Execute(null); });
            Scenes.Add<DiagnosticsViewModel>(list, "dialog-restore-read", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Read(shell); });
            Scenes.Add<DiagnosticsViewModel>(list, "dialog-restore-same", new Sample { SameBackup = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Read(shell); });
            Scenes.Add<DiagnosticsViewModel>(list, "dialog-restore-wider", new Sample { WiderBackup = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Read(shell); });
            Scenes.Add<DiagnosticsViewModel>(list, "dialog-restore-wider-unconfirmed", new Sample { WiderBackup = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Read(shell);
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Failing(list, "dialog-restore-error", "备份密码不正确，或文件已损坏。", delegate(ShellViewModel shell) { Read(shell); });
            Scenes.Add<DiagnosticsViewModel>(list, "diagnostics-restoring", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Read(shell);
                jobs.Hold = true;
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Scenes.Add<DiagnosticsViewModel>(list, "diagnostics-restored", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Read(shell);
                shell.Dialog.AcceptCommand.Execute(null);
            });
        }

        static void Failing(List<Scene> list, string name, string text, Action<ShellViewModel> work)
        {
            Sample failing = new Sample();
            Scenes.Add<DiagnosticsViewModel>(list, name, failing, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                failing.Fail = text;
                work(shell);
                failing.Fail = null;
            });
        }

        static DiagnosticsViewModel Page(ShellViewModel shell)
        {
            return (DiagnosticsViewModel)shell.Page;
        }

        static CheckRow Run(ShellViewModel shell)
        {
            CheckRow row = Page(shell).Checks[Changes];
            row.Run.Execute(null);
            return row;
        }

        static void Read(ShellViewModel shell)
        {
            Page(shell).Restore.Execute(null);
            ((RestoreDialog)shell.Dialog).File = "C:\\Temp\\u8co-20260110-1000.u8co-backup";
            shell.Dialog.AcceptCommand.Execute(null);
        }
    }
}
