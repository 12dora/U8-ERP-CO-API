using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>事件推送页的一个账套。</summary>
    public sealed class EventAccountRow
    {
        public EventAccountRow(EventsViewModel page, EventAccount account, EventReport report, AccountNames names)
        {
            DateTime read;
            string code = account.Account;
            Account = code;
            AccountName = names.Name(code);
            Operator = account.Operator ?? "未能读取";
            bool known = report.LastRead.TryGetValue(code ?? "", out read);
            LastRead = known ? EventTexts.Time(read) : "暂无";
            SetState(report.Errors.Exists(delegate(EventError x) { return x.Account == code; }), known, report.LiveFailure == null);
            Password = new Command(delegate { page.AskPassword(account); }, delegate { return page.Idle; });
            Remove = new Command(delegate { page.AskRemove(code); }, delegate { return page.Idle && page.Accounts.Count > 1; });
        }

        void SetState(bool failing, bool known, bool live)
        {
            Level = failing ? Level.Warn : known && live ? Level.Good : Level.Neutral;
            StateText = failing ? "有错误" : !known ? "未读取" : live ? "正常" : "未确认";
        }

        public string Account { get; private set; }

        /// <summary>未知时为 null。</summary>
        public string AccountName { get; private set; }
        public string Operator { get; private set; }
        public string LastRead { get; private set; }
        public Level Level { get; private set; }
        public string StateText { get; private set; }
        public ICommand Password { get; private set; }
        public ICommand Remove { get; private set; }
    }

    /// <summary>事件推送：推送状态、接收方、账套和最近的错误。</summary>
    public sealed class EventsViewModel : PageViewModel
    {
        sealed class Snapshot
        {
            public EventSettings Settings = new EventSettings();
            public EventReport Report = new EventReport();
            public RunState Run;
        }

        Snapshot _data;
        List<EventAccountRow> _accounts = new List<EventAccountRow>();
        CheckItem _test;

        // 测试时的设置，与现在的不同时结果不再显示。
        string _tested;
        bool _testing;

        // 最近一次读取的序号，和已经显示的那一次。
        int _asked;
        int _shown;

        public EventsViewModel(ShellViewModel shell)
            : base(shell, "事件推送", "Send")
        {
            Func<bool> idle = delegate { return Idle; };
            EditUrl = new Command(AskUrl, idle);
            Test = new Command(delegate { Forget(SendTest()); }, idle);
            ShowSecret = new Command(ShowPushSecret, idle);
            NewSecret = new Command(AskNewSecret, idle);
            Add = new Command(AskAdd, idle);
            OpenLogs = new Command(delegate { Forget(ShowLogs()); });
        }

        public ICommand EditUrl { get; private set; }
        public ICommand Test { get; private set; }
        public ICommand ShowSecret { get; private set; }
        public ICommand NewSecret { get; private set; }
        public ICommand Add { get; private set; }
        public ICommand OpenLogs { get; private set; }

        /// <summary>可以改设置：没有进行中的操作，显示的也是最近一次读取的内容。</summary>
        public bool Idle
        {
            get { return !Shell.Busy && !_testing && _shown == _asked; }
        }

        CheckItem Result
        {
            get { return _test != null && _tested == Data.Settings.Revision ? _test : null; }
        }

        Snapshot Data
        {
            get { return _data ?? new Snapshot(); }
        }

        public EventState State
        {
            get { return EventTexts.State(Data.Run, Data.Report); }
        }

        public List<KeyValuePair<string, string>> Blocked
        {
            get { return EventTexts.Blocked(Data.Report); }
        }

        // 服务停止后没有「正在失败」的事件。
        public bool HasBlocked
        {
            get { return Data.Run == RunState.Running && Blocked.Count > 0; }
        }

        public bool Http
        {
            get { return Data.Settings.Http; }
        }

        public bool NotHttp
        {
            get { return !Http; }
        }

        public string Url
        {
            get { return EventTexts.ShownUrl(Data.Settings.Url); }
        }

        public string TestText
        {
            get { return _testing ? "正在发送，等待接收方应答" : Result == null ? "向推送地址发送一个 type 为 test 的事件，不影响等待中的事件" : Result.Text; }
        }

        public string TestState
        {
            get { return _testing ? "发送中" : Result == null ? "未测试" : Result.Name; }
        }

        public Level TestLevel
        {
            get { return _testing || Result == null ? Level.Neutral : Result.Level; }
        }

        public List<EventAccountRow> Accounts
        {
            get { return _accounts; }
        }

        public List<EventError> Errors
        {
            get { return Data.Report.Errors; }
        }

        public bool HasErrors
        {
            get { return Errors.Count > 0; }
        }

        public string NoErrorsText
        {
            get { return Data.Report.Failure == null ? "无读取错误。" : "未能读取服务状态：" + Data.Report.Failure; }
        }

        public override bool Offered(Installation installation)
        {
            return installation != null && installation.HasEvents;
        }

        public override void Reset()
        {
            base.Reset();
            _asked++;
            _data = null;
            _test = null;
            _testing = false;
            _accounts = new List<EventAccountRow>();
        }

        // 只采用最近一次读取的结果；换安装时 Reset 使之前的读取作废。
        protected override async Task Load()
        {
            if (_data == null)
            {
                Status = Loading();
            }
            Backend backend = Backend;
            int asked = ++_asked;
            CommandManager.InvalidateRequerySuggested();
            Snapshot read;
            try
            {
                read = await Shell.Jobs.Run(delegate { return Read(backend); });
            }
            catch (Exception)
            {
                if (asked == _asked)
                {
                    throw;
                }
                return;
            }
            if (asked != _asked)
            {
                return;
            }
            _shown = asked;
            _data = read;
            Status = null;
            ShowAccounts();
            Forget(LoadNames(ShowAccounts));
        }

        void ShowAccounts()
        {
            Snapshot data = _data;
            if (data != null)
            {
                _accounts = data.Settings.Accounts.ConvertAll<EventAccountRow>(delegate(EventAccount x) { return new EventAccountRow(this, x, data.Report, Backend.AccountNames); });
            }
            Shown();
        }

        static Snapshot Read(Backend backend)
        {
            Snapshot data = new Snapshot { Settings = backend.Events.Settings(), Run = backend.Services.Status(ServiceKind.Events).State };
            data.Report = backend.Events.Report(data.Run == RunState.Running);
            return data;
        }

        void Shown()
        {
            Changed("State", "Blocked", "HasBlocked", "Http", "NotHttp", "Url", "Accounts", "Errors", "HasErrors", "NoErrorsText");
            Changed("TestText", "TestState", "TestLevel");
            CommandManager.InvalidateRequerySuggested();
        }

        public async Task SendTest()
        {
            Backend backend = Backend;
            string revision = null;
            _testing = true;
            Shown();
            CheckItem result = await Shell.Jobs.Run(delegate { return Try(backend.Events, out revision); });
            if (backend != Backend)
            {
                return;
            }
            _testing = false;
            _test = result;
            _tested = revision;
            await Reload();
        }

        static CheckItem Try(IEventsCommands events, out string revision)
        {
            revision = null;
            try
            {
                revision = events.Settings().Revision;
                string problem = events.Test();
                return problem == null ? new CheckItem("已送达", Level.Good, Now() + " 接收方已确认收到测试事件") : new CheckItem("未送达", Level.Bad, Now() + " " + problem);
            }
            catch (Exception ex)
            {
                return new CheckItem("结果未知", Level.Warn, Now() + " " + Message(ex));
            }
        }

        static string Now()
        {
            return DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        // 以下操作都记下发起时的安装；完成时换了安装的，结果和提示一律丢掉。
        async Task Saved(Backend backend, EventChange change, string done)
        {
            if (backend != Backend)
            {
                return;
            }
            await Reload();
            if (backend == Backend)
            {
                Notice = Done(done + (change.Restarted ? "服务已重新启动。" : ""), change);
            }
        }

        // 确认后执行；失败时脚本已放回原来的设置，重新读取后显示原因。返回是否成功。
        async Task<bool> Apply(string activity, Func<IEventsCommands, EventChange> work, string done)
        {
            Backend backend = Backend;
            EventChange change = null;
            string refused = null;
            try
            {
                change = await Shell.Run(activity, delegate { return work(backend.Events); });
            }
            catch (Exception ex)
            {
                refused = Message(ex);
            }
            if (change != null)
            {
                await Saved(backend, change, done);
            }
            else if (backend == Backend)
            {
                await Reload();
                if (backend == Backend)
                {
                    Notice = new Notice(Level.Bad, refused);
                }
            }
            return change != null && backend == Backend;
        }

        void AskUrl()
        {
            Backend backend = Backend;
            Shell.Open(new PushAddressDialog(Shell, backend.Events, Data.Settings.Url,
                delegate(EventChange change) { Forget(Saved(backend, change, "推送地址已保存。")); }));
        }

        void ShowPushSecret()
        {
            PushSecretDialog dialog = new PushSecretDialog(Shell, Backend.Events);
            Shell.Open(dialog);
            Forget(dialog.Read());
        }

        void AskNewSecret()
        {
            Shell.Open(new ConfirmDialog(Shell, "更换签名密钥", "更换并重新启动",
                "生成新的签名密钥并重新启动事件推送服务，原密钥立即失效。接收方须同步更新为新密钥，更新完成前将拒绝收到的事件。此期间的事件将保留并持续重试，不会丢失。",
                delegate { Forget(ReplaceSecret()); }) { Danger = true });
        }

        async Task ReplaceSecret()
        {
            if (await Apply("正在更换签名密钥并重新启动服务", delegate(IEventsCommands events) { return events.NewSecret(); }, "签名密钥已更换，接收方须更新为新密钥。"))
            {
                Notice = new Notice(Notice.Level, Notice.Text) { ActionText = "显示新密钥", Action = ShowSecret };
            }
        }

        void AskAdd()
        {
            Backend backend = Backend;
            Shell.Open(new EventAccountDialog(Shell, backend.Events, Data.Settings.Accounts,
                delegate(EventChange change, string account) { Forget(Saved(backend, change, "账套 " + backend.AccountNames.Label(account) + " 已添加。")); }));
        }

        public void AskPassword(EventAccount account)
        {
            Backend backend = Backend;
            Shell.Open(new EventAccountDialog(Shell, backend.Events, account,
                delegate(EventChange change, string code) { Forget(Saved(backend, change, "账套 " + backend.AccountNames.Label(code) + " 的操作员和密码已保存。")); }));
        }

        public void AskRemove(string account)
        {
            string label = Backend.AccountNames.Label(account);
            Shell.Open(new ConfirmDialog(Shell, "移除账套 " + label, "移除并重新启动",
                "停止读取该账套的数据变更，并删除已保存的操作员和密码。等待中的事件保留在状态库中；重新添加账套后，从移除时的位置继续推送。",
                delegate
                {
                    Forget(Apply("正在移除账套 " + label + " 并重新启动服务", delegate(IEventsCommands events) { return events.RemoveAccount(account); },
                        "账套 " + label + " 已移除。"));
                }) { Danger = true });
        }

        async Task ShowLogs()
        {
            IEventsCommands events = Backend.Events;
            string folder = await Shell.Jobs.Run(delegate { return events.LogFolder(); });
            if (!Shell.Desktop.OpenDirectory(folder))
            {
                Notice = new Notice(Level.Warn, "日志文件夹不存在：" + folder);
            }
        }
    }
}
