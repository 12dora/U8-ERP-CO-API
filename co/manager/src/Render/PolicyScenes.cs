using System.Collections.Generic;

namespace U8CoManager
{
    public static class PolicyScenes
    {
        public static void Add(List<Scene> list)
        {
            Scenes.Add<PolicyViewModel>(list, "policy-normal", new Sample(), null);
            Scenes.Add<PolicyViewModel>(list, "policy-off", new Sample { Policy = PolicyState.Off }, null);
            Scenes.Add<PolicyViewModel>(list, "policy-invalid", new Sample { Policy = PolicyState.Invalid }, null);
            Scenes.Add<PolicyViewModel>(list, "policy-paused", new Sample { PausedAll = true }, null);
            Scenes.Add<PolicyViewModel>(list, "policy-paused-one", new Sample { PausedSome = true }, null);
            Scenes.Add<PolicyViewModel>(list, "policy-readonly", new Sample { LongNumbers = true }, null);
            Scenes.Add<PolicyViewModel>(list, "policy-empty", new Sample { Empty = true }, null);
            Scenes.Add<PolicyViewModel>(list, "policy-error", new Sample { Fail = "无读取写入规则的权限。请以管理员身份运行本工具。" }, null);
            Scenes.AddLoading<PolicyViewModel>(list, "policy-loading");
            Scenes.Add<PolicyViewModel>(list, "policy-saved", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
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
            Scenes.Add<PolicyViewModel>(list, "dialog-pause", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Page(shell).Pause.Execute(null); });
            Scenes.Add<PolicyViewModel>(list, "dialog-pause-some", new Sample { Policy = PolicyState.Off }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).Pause.Execute(null);
                PauseDialog dialog = (PauseDialog)shell.Dialog;
                dialog.Some = true;
                dialog.Accounts[0].On = true;
                dialog.Reason = "月末结账";
            });
            Scenes.Add<PolicyViewModel>(list, "dialog-resume", new Sample { PausedAll = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).Banner.Action.Execute(null);
            });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-enable", new Sample { Policy = PolicyState.Off }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                shell.Page.Status.Action.Execute(null);
            });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-enable-review", new Sample { Policy = PolicyState.Off }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                shell.Page.Status.Action.Execute(null);
                ((ConfirmDialog)shell.Dialog).AcceptCommand.Execute(null);
            });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-times", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).EditTimes.Execute(null);
                ((PolicyTimesDialog)shell.Dialog).Add.Execute(null);
            });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-times-any", new Sample { Empty = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Page(shell).EditTimes.Execute(null);
            });
        }

        static void Rules(List<Scene> list)
        {
            Scenes.Add<PolicyViewModel>(list, "dialog-policy", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 0); });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-other", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 0).Rows[1].Open = true; });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-stock", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PolicyDialog dialog = Edit(shell, 0);
                dialog.SelectedGroup = dialog.Groups[2];
            });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-ledger", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PolicyDialog dialog = Edit(shell, 0);
                dialog.SelectedGroup = dialog.Groups[5];
                dialog.Rows[0].Open = true;
            });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-search", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 0).Search = "退货"; });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-search-none", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 0).Search = "没有的单据"; });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-all", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 2); });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-none", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Edit(shell, 1); });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-limits", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PolicyDialog dialog = Edit(shell, 0);
                dialog.Tab = 1;
                dialog.More = true;
            });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-limit-error", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                PolicyDialog dialog = Edit(shell, 0);
                dialog.Tab = 1;
                dialog.PerDay = "很多";
                dialog.AcceptCommand.Execute(null);
            });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-review", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Review(shell).Widening[0].On = true; });
            Scenes.Add<PolicyViewModel>(list, "dialog-policy-review-confirmed", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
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
