using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace U8CoManager
{
    public static partial class SelfTest
    {
        /// <summary>Hold 时把命令排队，Step 执行最早的一个，用来在两步之间改变情形。</summary>
        sealed class StepJobs : IJobs
        {
            readonly Queue<Action> _waiting = new Queue<Action>();

            public bool Hold { get; set; }

            public Task<T> Run<T>(Func<T> work)
            {
                TaskCompletionSource<T> done = new TaskCompletionSource<T>();
                Action finish = delegate { done.SetResult(work()); };
                if (Hold)
                {
                    _waiting.Enqueue(finish);
                }
                else
                {
                    finish();
                }
                return done.Task;
            }

            public void Step()
            {
                _waiting.Dequeue()();
            }
        }

        static DatabaseViewModel DatabasePage(Sample sample, StepJobs jobs)
        {
            ShellViewModel shell = new ShellViewModel(sample, jobs, new SampleDesktop());
            shell.Page = shell.Pages[Scenes.Database];
            return (DatabaseViewModel)shell.Page;
        }

        static void DropsOutdatedTestOnPage()
        {
            Sample sample = new Sample { DedicatedLogin = true };
            StepJobs jobs = new StepJobs();
            DatabaseViewModel page = DatabasePage(sample, jobs);
            page.Test.Execute(null);
            Same("通过", page.TestState);
            jobs.Hold = true;
            page.Test.Execute(null);
            jobs.Hold = false;
            sample.SavedRevision = "other";
            page.Refresh.Execute(null);
            jobs.Step();
            Same("未测试", page.TestState);
        }

        // 恢复为 U8 连接，在重新读取本页时换安装：不能对另一套安装提示重新启动。
        static string Restored(bool switched)
        {
            StepJobs jobs = new StepJobs();
            DatabaseViewModel page = DatabasePage(new Sample { DedicatedLogin = true, Several = true }, jobs);
            ShellViewModel shell = page.Shell;
            page.Restore.Execute(null);
            jobs.Hold = true;
            shell.Dialog.AcceptCommand.Execute(null);
            jobs.Step();
            jobs.Hold = false;
            if (switched)
            {
                shell.Installation = shell.Installations[1];
            }
            jobs.Step();
            return (shell.Dialog == null ? "无" : shell.Dialog.Title) + "|" + (page.Notice == null ? "无" : "有");
        }

        static void DropsRestartForOtherInstallation()
        {
            Same("重新启动 U8 连接服务|有", Restored(false));
            Same("无|无", Restored(true));
        }
    }
}
