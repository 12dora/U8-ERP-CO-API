using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>事件推送页：配对、解析、说明文字和换安装时的处理。</summary>
    public static partial class SelfTest
    {
        static string ShowEvents(params string[] names)
        {
            InstallationList list = new InstallationList();
            foreach (string name in names)
            {
                string file = name.EndsWith("-events", StringComparison.Ordinal) ? "u8co-events-service.exe" : name.EndsWith("-api", StringComparison.Ordinal) ? "u8co-api-service.exe" : "u8co-bridge.exe";
                list.Add(name, "\"C:\\x\\" + file + "\" --root \"C:\\x\\" + name + "\" --service-name " + name);
            }
            return string.Join(";", list.Pair().ConvertAll(delegate(Installation x) { return x.BridgeService + "+" + x.ApiService + "+" + x.EventsService; }).ToArray());
        }

        static void PairsEvents()
        {
            Same("u8co+u8co-api+u8co-events;demo++demo-events", ShowEvents("demo-events", "demo", "u8co", "u8co-api", "u8co-events"));
            Same("+u8co-api+u8co-events", ShowEvents("u8co-api", "u8co-events"));
            Same("++u8co-events", ShowEvents("u8co-events"));
            Same("u8co++;++push-events", ShowEvents("u8co", "push-events"));
            Same("u8co+u8co-api+;++demo-events", ShowEvents("u8co", "u8co-api", "demo-events"));
            Same("u8co++;+demo-api+demo-events", ShowEvents("u8co", "demo-api", "demo-events"));
            Same("u8co+demo-api+u8co-events", ShowEvents("u8co", "demo-api", "u8co-events"));
        }

        static string Window(params string[] args)
        {
            WindowOptions options = CommandLine.Window(args);
            if (options == null)
            {
                return "用法";
            }
            return options.Guide + "|" + options.ConnectLinux + "|" + options.ConnectAddress + "|" + options.Service;
        }

        static void ReadsWindowArguments()
        {
            Same("False|False|| True|False|| True|False||u8co False|False||demo",
                Window() + " " + Window("--guide") + " " + Window("--guide", "u8co") + " " + Window("--installation", "demo"));
            Same("True|False||demo True|False||demo",
                Window("--guide", "--installation", "demo") + " " + Window("--installation", "demo", "--guide"));
            Same("False|True|| False|True|192.0.2.20| False|True|192.0.2.20|u8co False|True|192.0.2.20|u8co False|True||u8co",
                Window("--connect-linux") + " " + Window("--connect-linux", "192.0.2.20") + " "
                + Window("--installation", "u8co", "--connect-linux", "192.0.2.20") + " "
                + Window("--connect-linux", "192.0.2.20", "--installation", "u8co") + " "
                + Window("--connect-linux", "--installation", "u8co"));
            Same("用法 用法 用法 用法 用法 用法",
                Window("--installation") + " " + Window("demo") + " " + Window("--guide", "a", "--installation", "b") + " "
                + Window("--guide", "--render") + " " + Window("--guide", "--connect-linux") + " " + Window("--connect-linux", "192.0.2.20", "extra"));
        }

        static void OffersEventsPage()
        {
            Same("概览 事件推送 诊断", PageTitles(new Sample { Bridge = false, Api = false, Events = true }));
            Same("True", PageTitles(new Sample()).Contains("事件推送").ToString());
            Same("False", PageTitles(new Sample { Events = false }).Contains("事件推送").ToString());
        }

        static string PageTitles(Sample sample)
        {
            ShellViewModel shell = new ShellViewModel(sample, new SampleJobs(), new SampleDesktop());
            return string.Join(" ", Array.ConvertAll(shell.Pages, delegate(PageViewModel x) { return x.Title; }));
        }

        static void BuildsEventsArguments()
        {
            Installation place = new Installation { EventsService = "x-events", EventsRoot = "E" };
            Line("--root E --service-name x-events --run status", EventsJson.Run(place, "status"));
            Line("--root E --service-name x-events --health", EventsJson.Health(place));
            Line("-NewPushSecret -Root E -ServiceName x-events -BridgeRoot none -Json", EventsJson.Set(place, "-NewPushSecret"));
            Line("-Target Bridge -BridgeRoot none -Root none -EventsRoot E -EventsServiceName x-events -Json", Arguments.RotateSecret(place));
            JsonMap row = JsonMap.Parse(EventsJson.Account(new EventLogin { Account = " 801 ", Operator = "op001", Password = "a\"\\ 密" })).Maps("accounts")[0];
            Same("801|op001|a\"\\ 密|3", row.Text("acc") + "|" + row.Text("operator") + "|" + row.Text("password") + "|" + row.Keys.Count);
        }

        static void ReadsEventsSettings()
        {
            Func<string, string> found = delegate(string file) { return file == "f" ? "op001" : null; };
            EventSettings settings = EventsJson.Settings(Parsed("{'publisher':{'kind':'http'},'push':{'url':'https://r.example.com/a?t=1'},'accounts':[{'acc':'801','operator_file':'f'}]}"), found);
            Same("True|801|op001|https://r.example.com/…", settings.Http + "|" + settings.Accounts[0].Account + "|" + settings.Accounts[0].Operator + "|" + EventTexts.ShownUrl(settings.Url));
            Same("False", EventsJson.Settings(Parsed("{}"), found).Http.ToString());
        }

        static EventReport Events(string json)
        {
            return EventsJson.Report(Parsed(json));
        }

        static string State(string json)
        {
            EventState state = EventTexts.State(RunState.Running, Events(json));
            return state.Level + "|" + state.Name + "|" + state.Text;
        }

        static void DescribesEventsState()
        {
            Same("Good|正常|暂无等待发送的事件。", State("{'outbox_size':0,'problems':[]}"));
            Same("Neutral|等待发送|有 2 个事件等待发送。", State("{'outbox_size':2}"));
            Same("Bad|推送失败|接收方拒绝了请求（状态码 401）。有 2 个事件等待发送。",
                State("{'outbox_size':2,'problems':['出箱首条事件 ab（seq 1）已连续发布失败 5 次：PublishError: HTTP 推送失败：状态码 401']}"));
            Same("Warn|需要处理|服务报告了异常，详见下方「最近的错误」。", State("{'problems':['线程 poller 已退出']}"));
            Same("已停止", EventTexts.State(RunState.Stopped, new EventReport()).Name);
            Same("状态未知", EventTexts.State(RunState.Running, new EventReport { Failure = "x" }).Name);
        }

        static string Live(string output, string error)
        {
            return EventsJson.Live(output, error).Failure ?? "有";
        }

        static void ChecksLiveReport()
        {
            Same("有|读状态失败: X", Live("{\"outbox_size\":0,\"problems\":[]}", "") + "|" + Live("{\"ok\":false,\"problems\":[\"读状态失败: X\"]}", ""));
            Same("服务正在运行，但状态地址无应答|b", Live("\n", "") + "|" + Live("", "a\nb\n"));
            Same("True|True", Live("{\"status\":\"ok\"}", "").Contains("其他程序") + "|" + Live("<html>", "").Contains("其他程序"));
        }

        static void ReadsListenerSwitch()
        {
            Same("False False", EventsJson.Listens(Parsed("{'health':{'listen':''}}")) + " " + EventsJson.Listens(Parsed("{'health':{'listen':' '}}")));
            Same("True True True True", EventsJson.Listens(Parsed("{'health':{'listen':'127.0.0.1:8090'}}")) + " " + EventsJson.Listens(Parsed("{'health':{}}")) + " "
                + EventsJson.Listens(Parsed("{}")) + " " + EventsJson.Listens(null));
        }

        static string Tested(int exitCode)
        {
            try
            {
                return EventTexts.TestResult(exitCode, "测试事件 a：HTTP 推送失败：RemoteDisconnected") ?? "已送达";
            }
            catch (ToolException ex)
            {
                return "未知 " + ex.Message;
            }
        }

        static void ReadsTestExitCodes()
        {
            Same("已送达|True", Tested(0) + "|" + Tested(1).StartsWith("未送达：", StringComparison.Ordinal));
            Same("未知 接收方可能已收到：接收方未应答即断开连接。请在接收方核对。", Tested(7));
            Same("未知 测试事件 a：HTTP 推送失败：RemoteDisconnected", Tested(2));
        }

        // problems 里的失败说的是上一个事件，首条已经是另一个。
        static void PrefersStructuredHead()
        {
            const string Failed = "'problems':['出箱首条事件 ab（seq 1）已连续发布失败 5 次：PublishError: HTTP 推送失败：状态码 401']}";
            Same("等待发送", EventTexts.State(RunState.Running, Events("{'outbox_size':1,'outbox_head':{'account':'801','failures':0,'error':null}," + Failed)).Name);
            Same("正常", EventTexts.State(RunState.Running, Events("{'outbox_size':0,'outbox_head':null," + Failed)).Name);
            Same("推送失败", EventTexts.State(RunState.Running, Events("{'outbox_size':1," + Failed)).Name);
        }

        static void KeepsWaitingEventsOnRemove()
        {
            ShellViewModel shell = new ShellViewModel(new Sample { Events = true }, new SampleJobs(), new SampleDesktop());
            shell.Show<EventsViewModel>().AskRemove("802");
            Same("True", ((ConfirmDialog)shell.Dialog).Text.Contains("等待中的事件保留在状态库中；").ToString());
        }

        static void MarksStoredReport()
        {
            const string Text = "{\"now\":\"2026-01-15T02:45:00Z\",\"outbox_size\":2,\"problems\":[]}";
            string stored = "有 2 个事件等待发送（状态库中的记录，截至 " + EventTexts.Time(new DateTime(2026, 1, 15, 2, 45, 0, DateTimeKind.Utc)) + "）。";
            EventState silent = EventTexts.State(RunState.Running, EventsJson.Saved(Text, "", true, new EventReport { Failure = "没有应答" }));
            Same("Warn|需要处理|没有应答。" + stored, silent.Level + "|" + silent.Name + "|" + silent.Text);
            EventState off = EventTexts.State(RunState.Running, EventsJson.Saved(Text, "", true, null));
            Same("等待发送|" + stored, off.Name + "|" + off.Text);
            Same("False", EventTexts.State(RunState.Stopped, EventsJson.Saved(Text, "", false, null)).Text.Contains("状态库").ToString());
            Same("b", EventsJson.Saved("", "a\nb", true, null).Failure);
        }

        static void ShowsOnlyOrigin()
        {
            Same("http://r.example.com:8080|https://r.example.com/…|https://r.example.com/…|未设置|地址格式不正确", EventTexts.ShownUrl("http://r.example.com:8080/") + "|"
                + EventTexts.ShownUrl("https://a:b@r.example.com/hooks/DEMO-001") + "|" + EventTexts.ShownUrl("https://r.example.com/?t=1") + "|" + EventTexts.ShownUrl(null) + "|" + EventTexts.ShownUrl("x"));
        }

        static void DescribesScriptResult()
        {
            ScriptResult rotated = new ScriptResult(Parsed("{'changed':['bridge','api'],'warnings':['没有更换。']}"));
            Same("True|已更换。涉及：U8 连接服务、API 服务。没有更换。", rotated.HasWarnings + "|" + rotated.Message("已更换。"));
            Same("已恢复。涉及：事件推送服务。", new ScriptResult(Parsed("{'restored':['events'],'warnings':[]}")).Message("已恢复。"));
            EventChange saved = new EventChange(Parsed("{'changed':['push_url'],'restarted':true}"));
            Same("True|False|已保存。", saved.Restarted + "|" + saved.HasWarnings + "|" + saved.Message("已保存。"));
        }

        static void DescribesBlockedEvent()
        {
            EventReport report = Events("{'outbox_size':3,'outbox_head':{'account':'801','type':'sale_order','code':'DEMO-001','id':7,'kind':'verified',"
                + "'created_at':'2026-01-15T02:20:00Z','failures':1,'error':'PublishError: HTTP 推送失败：ConnectionRefusedError'}}");
            List<KeyValuePair<string, string>> lines = EventTexts.Blocked(report);
            Same("账套 801，销售订单 DEMO-001，审核", lines[0].Value);
            Same(EventTexts.Time(new DateTime(2026, 1, 15, 2, 20, 0, DateTimeKind.Utc)), lines[1].Value);
            Same("True|True", lines[2].Value.Contains("端口") + "|" + lines[3].Value.StartsWith("后续仍有 2 个事件", StringComparison.Ordinal));
            report.PushError = null;
            Same("0", EventTexts.Blocked(report).Count.ToString());
            Same("未送达：无法连接接收方。", EventTexts.Undelivered("测试事件 a 未送达：HTTP 推送失败：OSError").Substring(0, 12));
            Same("Redis 不可用", EventTexts.Reason("RedisUnavailable: Redis 不可用"));
        }

        static void MergesEventErrors()
        {
            const string Failed = "'last_error':'U8CoError: 登录失败','last_poll_at':'2026-01-15T02:45:00Z'}";
            EventReport report = Events("{'types':[{'account':'801','type':'dispatch','last_ok_at':'2026-01-15T01:00:00Z'},{'account':'801','type':'sale_order','last_ok_at':'2026-01-15T02:00:00Z'},"
                + "{'account':'802','type':'sale_order'," + Failed + ",{'account':'802','type':'dispatch'," + Failed + ",{'account':'802','type':'archive:customer'," + Failed + "],"
                + "'problems':['802/dispatch 超过 600 秒没有成功轮询','801/bom 删除扫描失败：x']}");
            Same("2", report.Errors.Count.ToString());
            Same("802|销售订单等 3 种|登录失败|销售订单、发货单、基础档案 customer",
                report.Errors[0].Account + "|" + report.Errors[0].Types + "|" + report.Errors[0].Text + "|" + report.Errors[0].AllTypes);
            Same("801|物料清单|删除扫描失败：x", report.Errors[1].Account + "|" + report.Errors[1].Types + "|" + report.Errors[1].Text);
            Same("1|2", report.LastRead.Count + "|" + report.LastRead["801"].Hour);
        }

        // 更换密钥时换了安装：不在另一套安装的页面上显示密钥和提示。
        static string Replaced(bool switched)
        {
            StepJobs jobs = new StepJobs();
            ShellViewModel shell = new ShellViewModel(new Sample { Events = true, Several = true }, jobs, new SampleDesktop());
            EventsViewModel page = shell.Show<EventsViewModel>();
            page.NewSecret.Execute(null);
            jobs.Hold = true;
            shell.Dialog.AcceptCommand.Execute(null);
            jobs.Hold = false;
            if (switched)
            {
                shell.Installation = shell.Installations[1];
            }
            jobs.Step();
            return (shell.Dialog == null ? "无" : shell.Dialog.Title) + "|" + (page.Notice == null ? "无" : page.Notice.Text);
        }

        static void KeepsSecretWithItsInstallation()
        {
            Same("无|签名密钥已更换，接收方须更新为新密钥。服务已重新启动。", Replaced(false));
            Same("无|无", Replaced(true));
        }

        static void ShowsSecretOnRequest()
        {
            ShellViewModel shell = new ShellViewModel(new Sample { Events = true }, new SampleJobs(), new SampleDesktop());
            EventsViewModel page = shell.Show<EventsViewModel>();
            page.NewSecret.Execute(null);
            shell.Dialog.AcceptCommand.Execute(null);
            Same("True", (shell.Dialog == null).ToString());
            page.Notice.Action.Execute(null);
            PushSecretDialog dialog = (PushSecretDialog)shell.Dialog;
            Same("True", dialog.Secret.StartsWith("whsec_", StringComparison.Ordinal).ToString());
            shell.CloseDialog();
            Same("True", (dialog.Secret == null).ToString());
        }

        // 先发起的读取后显示出来，会盖住刚保存的内容。
        static void ShowsOnlyLatestEvents()
        {
            StepJobs jobs = new StepJobs();
            Sample sample = new Sample { Events = true };
            EventsViewModel page = new ShellViewModel(sample, jobs, new SampleDesktop()).Show<EventsViewModel>();
            Same("正常|True", page.State.Name + "|" + page.Add.CanExecute(null));
            jobs.Hold = true;
            page.Refresh.Execute(null);
            page.Refresh.Execute(null);
            sample.EventsWaiting = 1;
            jobs.Step();
            Same("正常|False", page.State.Name + "|" + page.Add.CanExecute(null));
            jobs.Step();
            Same("等待发送|True", page.State.Name + "|" + page.Add.CanExecute(null));
        }

        static void DropsEventTestOfOtherSettings()
        {
            Sample sample = new Sample { Events = true };
            EventsViewModel page = new ShellViewModel(sample, new SampleJobs(), new SampleDesktop()).Show<EventsViewModel>();
            page.Test.Execute(null);
            Same("已送达", page.TestState);
            page.Refresh.Execute(null);
            Same("已送达", page.TestState);
            sample.EventsRevision = "r2";
            page.Refresh.Execute(null);
            Same("未测试", page.TestState);
            sample.TestUnknown = true;
            page.Test.Execute(null);
            Same("结果未知", page.TestState);
        }

        static void RejectsKnownEventAccount()
        {
            ShellViewModel shell = new ShellViewModel(new Sample { Events = true }, new SampleJobs(), new SampleDesktop());
            shell.Show<EventsViewModel>().Add.Execute(null);
            EventAccountDialog dialog = (EventAccountDialog)shell.Dialog;
            dialog.Login.Account = "801";
            dialog.AcceptCommand.Execute(null);
            Same("True", dialog.Error.Contains("已在推送列表中").ToString());
            dialog.Login.Account = "803";
            dialog.Login.Operator = "op001";
            dialog.Login.Password = "x";
            dialog.AcceptCommand.Execute(null);
            Same("True|", (shell.Dialog == null) + "|" + dialog.Login.Password);
        }
    }
}
