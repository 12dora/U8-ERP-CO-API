using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>修改推送地址。地址是否正确由脚本判断，不正确时留在对话框里。</summary>
    public sealed class PushAddressDialog : DialogViewModel
    {
        readonly IEventsCommands _events;
        readonly Action<EventChange> _done;

        public PushAddressDialog(ShellViewModel shell, IEventsCommands events, string url, Action<EventChange> done)
            : base(shell, "推送地址", "保存并重新启动")
        {
            Width = WideWidth;
            _events = events;
            _done = done;
            Url = url;
        }

        public string Url { get; set; }

        protected override async Task Accept()
        {
            string url = Url;
            if (string.IsNullOrWhiteSpace(url))
            {
                throw new ToolException("请填写推送地址。");
            }
            EventChange change = await Shell.Run("正在保存推送地址并重新启动服务", delegate { return _events.SaveUrl(url); });
            Shell.CloseDialog();
            _done(change);
        }
    }

    /// <summary>添加账套，或更改已有账套的操作员和密码。</summary>
    public sealed class EventAccountDialog : DialogViewModel
    {
        readonly IEventsCommands _events;
        readonly List<EventAccount> _existing;
        readonly Action<EventChange, string> _done;

        public EventAccountDialog(ShellViewModel shell, IEventsCommands events, List<EventAccount> existing, Action<EventChange, string> done)
            : base(shell, "添加账套", "添加并重新启动")
        {
            _events = events;
            _existing = existing;
            _done = done;
            Login = new EventLogin();
        }

        public EventAccountDialog(ShellViewModel shell, IEventsCommands events, EventAccount account, Action<EventChange, string> done)
            : base(shell, "账套 " + shell.Backend.AccountNames.Label(account.Account) + " 的操作员和密码", "保存并重新启动")
        {
            _events = events;
            _done = done;
            Login = new EventLogin { Account = account.Account, Operator = account.Operator };
        }

        public EventLogin Login { get; private set; }

        public bool Adding
        {
            get { return _existing != null; }
        }

        public string Text
        {
            get
            {
                return Adding ? "服务使用该操作员读取 U8，仅推送其有权限查看的单据。账套须先在 U8 连接服务中开放。"
                    : "服务使用该操作员读取 U8。在 U8 中修改密码后，请在此填写新密码。";
            }
        }

        public override void Closed()
        {
            Login.Password = null;
        }

        protected override async Task Accept()
        {
            string account = Checked();
            string label = Shell.Backend.AccountNames.Label(account);
            EventLogin login = Login;
            EventChange change = await Shell.Run("正在保存账套 " + label + " 并重新启动服务", delegate { return _events.SaveAccount(login); });
            Shell.CloseDialog();
            _done(change, account);
        }

        // 脚本把已有的账套当作更新，添加时先核对。
        string Checked()
        {
            string account = (Login.Account ?? "").Trim();
            if (account.Length == 0)
            {
                throw new ToolException("请填写账套号。");
            }
            if (Adding && _existing.Exists(delegate(EventAccount x) { return x.Account == account; }))
            {
                throw new ToolException("账套 " + account + " 已在推送列表中。如需更改操作员或密码，请单击该账套的「更改密码」。");
            }
            if (string.IsNullOrWhiteSpace(Login.Operator) || string.IsNullOrEmpty(Login.Password))
            {
                throw new ToolException("请填写操作员编码和密码。");
            }
            return account;
        }
    }

    /// <summary>显示签名密钥，可以复制。</summary>
    public sealed class PushSecretDialog : DialogViewModel
    {
        readonly IEventsCommands _events;
        string _copyText = "复制";
        string _secret;

        public PushSecretDialog(ShellViewModel shell, IEventsCommands events)
            : base(shell, "签名密钥", "关闭")
        {
            _events = events;
            CancelText = null;
            EnterAccepts = false;
            Copy = new Command(delegate { CopyText = Shell.Desktop.Copy(Secret) ? "已复制" : "重试"; }, delegate { return Secret != null; });
        }

        public string Secret
        {
            get { return _secret; }
            private set { Set(ref _secret, value, "Secret"); }
        }

        public ICommand Copy { get; private set; }

        public string CopyText
        {
            get { return _copyText; }
            set { Set(ref _copyText, value, "CopyText"); }
        }

        /// <summary>对话框打开后读取；读完之前不能关闭。</summary>
        public Task Read()
        {
            return Perform(async delegate { Secret = await Shell.Jobs.Run(_events.Secret); });
        }

        public override void Closed()
        {
            Secret = null;
        }

        protected override Task Accept()
        {
            Shell.CloseDialog();
            return Task.FromResult(true);
        }
    }
}
