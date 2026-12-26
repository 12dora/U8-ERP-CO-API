using System;
using System.Collections.Generic;

namespace U8CoManager
{
    public static class EventsScenes
    {
        const string Refused = "PublishError: HTTP 推送失败：状态码 401";

        public static void Add(List<Scene> list)
        {
            Pages(list);
            Tests(list);
            Dialogs(list);
            Scenes.Add<OverviewViewModel>(list, "overview-events", new Sample(), null);
            Scenes.Add<OverviewViewModel>(list, "overview-events-only", new Sample { Bridge = false, Api = false }, null);
            Scenes.Add<DiagnosticsViewModel>(list, "diagnostics-events-only", new Sample { Bridge = false, Api = false }, null);
        }

        static void Scene(List<Scene> list, string name, Sample sample, Action<EventsViewModel, SampleJobs> then)
        {
            Scenes.Add<EventsViewModel>(list, name, sample, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                if (then != null)
                {
                    then((EventsViewModel)shell.Page, jobs);
                }
            });
        }

        static void Pages(List<Scene> list)
        {
            Scene(list, "events-normal", new Sample(), null);
            Scene(list, "events-waiting", new Sample { EventsWaiting = 3 }, null);
            Scene(list, "events-blocked", new Sample { EventsWaiting = 13, PushFails = Refused }, null);
            Scene(list, "events-read-error", new Sample { ReadFails = true }, null);
            Scenes.AddBottom<EventsViewModel>(list, "events-read-error-bottom", new Sample { ReadFails = true });
            Scene(list, "events-silent", new Sample { EventsSilent = "服务正在运行，但状态地址无应答", EventsWaiting = 3 }, null);
            Scene(list, "events-stopped", new Sample { EventsStopped = true, EventsWaiting = 2 }, null);
            Scene(list, "events-redis", new Sample { EventsRedis = true }, null);
            Scene(list, "events-error", new Sample { Fail = "未能读取 C:\\ProgramData\\U8Co\\events\\config\\config.json。" }, null);
        }

        static void Tests(List<Scene> list)
        {
            Scene(list, "events-test-done", new Sample(), delegate(EventsViewModel page, SampleJobs jobs) { page.Test.Execute(null); });
            Scene(list, "events-test-failed", new Sample { PushFails = "PublishError: HTTP 推送失败：TimeoutError" }, delegate(EventsViewModel page, SampleJobs jobs) { page.Test.Execute(null); });
            Scene(list, "events-test-unknown", new Sample { TestUnknown = true }, delegate(EventsViewModel page, SampleJobs jobs) { page.Test.Execute(null); });
            Scene(list, "events-testing", new Sample(), delegate(EventsViewModel page, SampleJobs jobs)
            {
                jobs.Hold = true;
                page.Test.Execute(null);
            });
        }

        static void Dialogs(List<Scene> list)
        {
            Scene(list, "dialog-events-url", new Sample(), delegate(EventsViewModel page, SampleJobs jobs) { page.EditUrl.Execute(null); });
            Sample wrong = new Sample();
            Scene(list, "dialog-events-url-error", wrong, delegate(EventsViewModel page, SampleJobs jobs)
            {
                page.EditUrl.Execute(null);
                wrong.Fail = "推送地址应为 http(s)://主机[:端口]/路径：只用 ASCII 字符，不带账号口令和片段";
                page.Shell.Dialog.AcceptCommand.Execute(null);
                wrong.Fail = null;
            });
            Scene(list, "events-url-saved", new Sample(), delegate(EventsViewModel page, SampleJobs jobs)
            {
                page.EditUrl.Execute(null);
                page.Shell.Dialog.AcceptCommand.Execute(null);
            });
            Scene(list, "events-saved-warning", new Sample { EventsStopped = true }, delegate(EventsViewModel page, SampleJobs jobs)
            {
                page.EditUrl.Execute(null);
                page.Shell.Dialog.AcceptCommand.Execute(null);
            });
            Scene(list, "dialog-events-secret", new Sample(), delegate(EventsViewModel page, SampleJobs jobs) { page.ShowSecret.Execute(null); });
            Scene(list, "dialog-events-new-secret", new Sample(), delegate(EventsViewModel page, SampleJobs jobs) { page.NewSecret.Execute(null); });
            Scene(list, "events-new-secret-done", new Sample(), delegate(EventsViewModel page, SampleJobs jobs)
            {
                page.NewSecret.Execute(null);
                page.Shell.Dialog.AcceptCommand.Execute(null);
            });
            Scene(list, "dialog-events-account", new Sample(), delegate(EventsViewModel page, SampleJobs jobs) { page.Add.Execute(null); });
            Scene(list, "dialog-events-password", new Sample(), delegate(EventsViewModel page, SampleJobs jobs) { page.Accounts[0].Password.Execute(null); });
            Scene(list, "dialog-events-remove", new Sample(), delegate(EventsViewModel page, SampleJobs jobs) { page.Accounts[1].Remove.Execute(null); });
        }
    }
}
