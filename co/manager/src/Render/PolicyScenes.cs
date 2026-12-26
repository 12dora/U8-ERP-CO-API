using System.Collections.Generic;

namespace U8CoManager
{
    public static class PolicyScenes
    {
        public static void Add(List<Scene> list)
        {
            Scenes.Add(list, "policy-normal", Scenes.Policy, new Sample(), null);
            Scenes.Add(list, "policy-off", Scenes.Policy, new Sample { Policy = PolicyState.Off }, null);
            Scenes.Add(list, "policy-invalid", Scenes.Policy, new Sample { Policy = PolicyState.Invalid }, null);
            Scenes.Add(list, "policy-paused", Scenes.Policy, new Sample { PausedAll = true }, null);
            Scenes.Add(list, "policy-paused-one", Scenes.Policy, new Sample { PausedSome = true }, null);
            Scenes.Add(list, "policy-readonly", Scenes.Policy, new Sample { LongNumbers = true }, null);
            Scenes.Add(list, "policy-empty", Scenes.Policy, new Sample { Empty = true }, null);
            Scenes.Add(list, "policy-error", Scenes.Policy, new Sample { Fail = "没有读取写入规则的权限。请以管理员身份运行本工具。" }, null);
            Scenes.AddLoading(list, "policy-loading", Scenes.Policy);
            Scenes.Add(list, "policy-saved", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Confirm(Review(shell)).AcceptCommand.Execute(null);
            });
            Pauses(list);
            Rules(list);
        }

        static PolicyViewModel Page(ShellViewModel shell)
        {
            return (PolicyViewModel)shell.Page;
        }

        static void Pauses(List<Scene> list)
        {
            Scenes.Add(list, "dialog-pause", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Page(shell).Pause.Execute(null); });
            Scenes.Add(list, "dialog-pause-some", Scenes.Policy, new Sample { Policy = PolicyState.Off }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).Pause.Execute(null);
                PauseDialog dialog = (PauseDialog)shell.Dialog;
                dialog.Some = true;
                dialog.Accounts[0].On = true;
                dialog.Reason = "月末结账";
            });
            Scenes.Add(list, "dialog-resume", Scenes.Policy, new Sample { PausedAll = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).Banner.Action.Execute(null);
            });
            Scenes.Add(list, "dialog-policy-enable", Scenes.Policy, new Sample { Policy = PolicyState.Off }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                shell.Page.Status.Action.Execute(null);
            });
            Scenes.Add(list, "dialog-policy-enable-review", Scenes.Policy, new Sample { Policy = PolicyState.Off }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                shell.Page.Status.Action.Execute(null);
                ((ConfirmDialog)shell.Dialog).AcceptCommand.Execute(null);
            });
            Scenes.Add(list, "dialog-policy-times", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).EditTimes.Execute(null);
                ((PolicyTimesDialog)shell.Dialog).Add.Execute(null);
            });
            Scenes.Add(list, "dialog-policy-times-any", Scenes.Policy, new Sample { Empty = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).EditTimes.Execute(null);
            });
        }

        static void Rules(List<Scene> list)
        {
            Scenes.Add(list, "dialog-policy", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 0); });
            Scenes.Add(list, "dialog-policy-other", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 0).Rows[1].Open = true; });
            Scenes.Add(list, "dialog-policy-stock", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PolicyDialog dialog = Edit(shell, 0);
                dialog.SelectedGroup = dialog.Groups[2];
            });
            Scenes.Add(list, "dialog-policy-ledger", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PolicyDialog dialog = Edit(shell, 0);
                dialog.SelectedGroup = dialog.Groups[5];
                dialog.Rows[0].Open = true;
            });
            Scenes.Add(list, "dialog-policy-search", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 0).Search = "退货"; });
            Scenes.Add(list, "dialog-policy-search-none", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 0).Search = "没有的单据"; });
            Scenes.Add(list, "dialog-policy-all", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 2); });
            Scenes.Add(list, "dialog-policy-none", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 1); });
            Scenes.Add(list, "dialog-policy-limits", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PolicyDialog dialog = Edit(shell, 0);
                dialog.Tab = 1;
                dialog.More = true;
            });
            Scenes.Add(list, "dialog-policy-limit-error", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PolicyDialog dialog = Edit(shell, 0);
                dialog.Tab = 1;
                dialog.PerDay = "很多";
                dialog.AcceptCommand.Execute(null);
            });
            Scenes.Add(list, "dialog-policy-review", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Review(shell).Widening[0].On = true; });
            Scenes.Add(list, "dialog-policy-review-confirmed", Scenes.Policy, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Confirm(Review(shell));
            });
        }

        static PolicyDialog Edit(ShellViewModel shell, int row)
        {
            Page(shell).Rows[row].Edit.Execute(null);
            return (PolicyDialog)shell.Dialog;
        }

        static PolicyReviewDialog Review(ShellViewModel shell)
        {
            Edit(shell, 0).AcceptCommand.Execute(null);
            return (PolicyReviewDialog)shell.Dialog;
        }

        static PolicyReviewDialog Confirm(PolicyReviewDialog dialog)
        {
            foreach (Option item in dialog.Widening)
            {
                item.On = true;
            }
            return dialog;
        }
    }
}
