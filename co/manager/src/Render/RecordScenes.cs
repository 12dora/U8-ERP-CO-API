using System;
using System.Collections.Generic;

namespace U8CoManager
{
    public static class UsageScenes
    {
        public static void Add(List<Scene> list)
        {
            Scenes.Add(list, "usage-normal", Scenes.Usage, new Sample(), null);
            Scenes.AddBottom(list, "usage-bottom", Scenes.Usage, new Sample());
            Scenes.Add(list, "usage-no-failures", Scenes.Usage, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                ((UsageViewModel)shell.Page).Rows[1].Select.Execute(null);
            });
            Scenes.Add(list, "usage-off", Scenes.Usage, new Sample { StatsOff = true }, null);
            Scenes.Add(list, "usage-empty", Scenes.Usage, new Sample { Empty = true }, null);
            Scenes.Add(list, "usage-bridge-only", Scenes.Usage, new Sample { Api = false }, null);
            Scenes.Add(list, "usage-error", Scenes.Usage, new Sample { Fail = "统计文件正在被其他程序使用，请稍后重试。" }, null);
            Scenes.AddLoading(list, "usage-loading", Scenes.Usage);
        }
    }

    public static class MaintenanceScenes
    {
        const int Changes = 3;

        public static void Add(List<Scene> list)
        {
            Scenes.Add(list, "diagnostics-changes", Scenes.Diagnostics, new Sample { Changed = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Run(shell); });
            Scenes.Add(list, "diagnostics-no-baseline", Scenes.Diagnostics, new Sample { NoBaseline = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Run(shell); });
            Scenes.Add(list, "diagnostics-changes-accepted", Scenes.Diagnostics, new Sample { Changed = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Run(shell).Action.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Scenes.Add(list, "dialog-accept-changes", Scenes.Diagnostics, new Sample { Changed = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Run(shell).Action.Execute(null);
            });
            Scenes.Add(list, "dialog-rotate-secret", Scenes.Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Page(shell).RotateSecret.Execute(null); });
            Scenes.Add(list, "dialog-rotate-secret-bridge", Scenes.Diagnostics, new Sample { Api = false }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).RotateSecret.Execute(null);
            });
            Scenes.Add(list, "diagnostics-rotated-warning", Scenes.Diagnostics, new Sample { SkipsEvents = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).RotateSecret.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Scenes.AddBottom(list, "diagnostics-bottom", Scenes.Diagnostics, new Sample());
            Backups(list);
        }

        static void Backups(List<Scene> list)
        {
            Scenes.Add(list, "dialog-backup", Scenes.Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Page(shell).Backup.Execute(null); });
            Scenes.Add(list, "dialog-backup-error", Scenes.Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).Backup.Execute(null);
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Scenes.Add(list, "diagnostics-backup-done", Scenes.Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PageViewModel.Forget(Page(shell).BackupTo("C:\\Temp\\u8co-20260115-1045.u8co-backup", "x"));
            });
            Scenes.Add(list, "dialog-restore", Scenes.Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Page(shell).Restore.Execute(null); });
            Scenes.Add(list, "dialog-restore-read", Scenes.Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Read(shell); });
            Scenes.Add(list, "dialog-restore-same", Scenes.Diagnostics, new Sample { SameBackup = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Read(shell); });
            Scenes.Add(list, "dialog-restore-wider", Scenes.Diagnostics, new Sample { WiderBackup = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Read(shell); });
            Scenes.Add(list, "dialog-restore-wider-unconfirmed", Scenes.Diagnostics, new Sample { WiderBackup = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Read(shell);
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Failing(list, "dialog-restore-error", "备份密码不正确，或文件已损坏。", delegate(ShellViewModel shell) { Read(shell); });
            Scenes.Add(list, "diagnostics-restoring", Scenes.Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Read(shell);
                jobs.Hold = true;
                shell.Dialog.AcceptCommand.Execute(null);
            });
            Scenes.Add(list, "diagnostics-restored", Scenes.Diagnostics, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Read(shell);
                shell.Dialog.AcceptCommand.Execute(null);
            });
        }

        static void Failing(List<Scene> list, string name, string text, Action<ShellViewModel> work)
        {
            Sample failing = new Sample();
            Scenes.Add(list, name, Scenes.Diagnostics, failing, delegate(ShellViewModel shell, SampleJobs jobs)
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
