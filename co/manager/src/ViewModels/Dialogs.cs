using System;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>窗口内的对话框。Accept 返回后关闭；抛出错误时留在原处并显示原因。</summary>
    public abstract class DialogViewModel : Observable
    {
        const double NormalWidth = 496;
        protected const double WideWidth = 592;
        string _error;
        bool _working;

        protected DialogViewModel(ShellViewModel shell, string title, string acceptText)
        {
            Shell = shell;
            Title = title;
            AcceptText = acceptText;
            CancelText = "取消";
            EnterAccepts = true;
            Width = NormalWidth;
            AcceptCommand = new Command(delegate { PageViewModel.Forget(Submit()); }, delegate { return !_working && CanAccept; });
            CancelCommand = new Command(Cancel, delegate { return CanCancel; });
        }

        protected ShellViewModel Shell { get; private set; }
        public string Title { get; private set; }
        public double Width { get; protected set; }

        /// <summary>占满窗口的高度，内容自己滚动。用于含表格的对话框。</summary>
        public bool Fill { get; protected set; }

        public string AcceptText { get; private set; }

        /// <summary>null 表示不显示取消按钮。</summary>
        public string CancelText { get; protected set; }

        /// <summary>按钮用红色，打开时焦点在取消上。用于停用、删除等会让调用失败的操作。</summary>
        public bool Danger { get; set; }

        /// <summary>回车是否等同确定按钮。</summary>
        public bool EnterAccepts { get; protected set; }

        public string AcceptLabel
        {
            get { return _working ? "请稍候" : AcceptText; }
        }

        public ICommand AcceptCommand { get; private set; }
        public ICommand CancelCommand { get; private set; }

        public string Error
        {
            get { return _error; }
            set { Set(ref _error, value, "Error"); }
        }

        public bool Working
        {
            get { return _working; }
        }

        /// <summary>为假时确定按钮不可用。</summary>
        protected virtual bool CanAccept
        {
            get { return true; }
        }

        /// <summary>为假时不能关闭。执行期间可以关闭的对话框自己停止操作，并忽略之后的结果。</summary>
        protected virtual bool CanCancel
        {
            get { return !_working; }
        }

        public async Task Submit()
        {
            if (CanAccept)
            {
                await Perform(Accept);
            }
        }

        /// <summary>执行对话框里的一个操作：期间按钮不可用，出错时显示原因。</summary>
        protected async Task Perform(Func<Task> work)
        {
            Error = null;
            SetWorking(true);
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                Error = PageViewModel.Message(ex);
            }
            finally
            {
                SetWorking(false);
            }
        }

        void SetWorking(bool value)
        {
            _working = value;
            Changed("Working", "AcceptLabel");
            CommandManager.InvalidateRequerySuggested();
        }

        protected void SetAcceptText(string text)
        {
            AcceptText = text;
            Changed("AcceptLabel");
        }

        protected virtual void Cancel()
        {
            Shell.CloseDialog();
        }

        /// <summary>对话框打开期间每秒调用一次。</summary>
        public virtual void Tick()
        {
        }

        /// <summary>对话框关闭后调用，清除密码和令牌。</summary>
        public virtual void Closed()
        {
        }

        protected abstract Task Accept();
    }

    public sealed class ConfirmDialog : DialogViewModel
    {
        readonly Action _accept;

        public ConfirmDialog(ShellViewModel shell, string title, string acceptText, string text, Action accept)
            : base(shell, title, acceptText)
        {
            Text = text;
            EnterAccepts = false;
            _accept = accept;
        }

        public string Text { get; private set; }

        /// <summary>逐条列出的改动，可以为 null。</summary>
        public string[] Items { get; set; }

        protected override Task Accept()
        {
            Shell.CloseDialog();
            _accept();
            return Task.FromResult(true);
        }
    }

    /// <summary>有效期等只有几个固定值的选项。Value 为 null 有自己的含义（长期、不变）。</summary>
    public sealed class Choice
    {
        public Choice(string text, int? value)
        {
            Text = text;
            Value = value;
        }

        public string Text { get; private set; }
        public int? Value { get; private set; }

        public static Choice[] Lifetimes()
        {
            return new Choice[] { new Choice("长期有效", null), new Choice("90 天", 90), new Choice("180 天", 180), new Choice("1 年", 365) };
        }

        public override string ToString()
        {
            return Text;
        }
    }

    public sealed class CreateKeyDialog : DialogViewModel
    {
        readonly Action<NewKey> _done;
        readonly IKeyCommands _keys;
        bool _allAccounts;

        public CreateKeyDialog(ShellViewModel shell, IKeyCommands keys, Action<NewKey> done)
            : base(shell, "新建密钥", "新建")
        {
            _keys = keys;
            _done = done;
            Request = new KeyRequest { Read = true };
            Lifetimes = Choice.Lifetimes();
            Lifetime = Lifetimes[0];
        }

        public KeyRequest Request { get; private set; }

        public string NameRule
        {
            get { return KeyRequest.NameRule + "。"; }
        }

        public Choice[] Lifetimes { get; private set; }
        public Choice Lifetime { get; set; }
        public bool More { get; set; }

        public bool AllAccounts
        {
            get { return _allAccounts; }
            set
            {
                Set(ref _allAccounts, value, "AllAccounts");
                Changed("SomeAccounts");
            }
        }

        public bool SomeAccounts
        {
            get { return !_allAccounts; }
            set { AllAccounts = !value; }
        }

        protected override async Task Accept()
        {
            KeyRequest request = Request;
            if (!KeyRequest.NameAllowed(request.Name))
            {
                throw new ToolException("调用方名称须" + KeyRequest.NameRule + "。");
            }
            request.Days = Lifetime.Value;
            string typed = request.Accounts;
            request.Accounts = AllAccounts ? "all" : typed;
            try
            {
                NewKey key = await Shell.Jobs.Run(delegate { return _keys.Create(request); });
                _done(key);
            }
            finally
            {
                request.Accounts = typed;
            }
        }
    }

    public sealed class RotateKeyDialog : DialogViewModel
    {
        readonly Action<NewKey> _done;
        readonly IKeyCommands _keys;
        readonly KeyInfo _key;

        public RotateKeyDialog(ShellViewModel shell, IKeyCommands keys, KeyInfo key, Action<NewKey> done)
            : base(shell, "更换密钥", "更换")
        {
            _keys = keys;
            _key = key;
            _done = done;
            OldChoices = new Choice[]
            {
                new Choice("24 小时后失效", 24), new Choice("7 天后失效", 168), new Choice("立即失效", 0), new Choice("继续有效", null)
            };
            Old = OldChoices[0];
            Lifetimes = Choice.Lifetimes();
            Lifetime = Lifetimes[HasExpiry ? 3 : 0];
        }

        public string Name
        {
            get { return _key.Name; }
        }

        public bool HasExpiry
        {
            get { return _key.ExpiresAt != null; }
        }

        public Choice[] OldChoices { get; private set; }
        public Choice Old { get; set; }
        public Choice[] Lifetimes { get; private set; }
        public Choice Lifetime { get; set; }

        protected override async Task Accept()
        {
            RotateRequest request = new RotateRequest
            {
                Id = _key.Id, OldHours = Old.Value, HadExpiry = HasExpiry, Days = Lifetime.Value
            };
            NewKey key = await Shell.Jobs.Run(delegate { return _keys.Rotate(request); });
            _done(key);
        }
    }

    /// <summary>新密钥只在这里显示一次。</summary>
    public sealed class TokenDialog : DialogViewModel
    {
        string _copyText = "复制";

        public TokenDialog(ShellViewModel shell, NewKey key)
            : base(shell, "密钥已生成", "已保存，关闭")
        {
            CancelText = null;
            EnterAccepts = false;
            Name = key.Key.Name;
            Token = key.Token;
            Copy = new Command(delegate { CopyText = Shell.Desktop.Copy(Token) ? "已复制" : "重试"; });
        }

        public string Name { get; private set; }
        public string Token { get; private set; }
        public ICommand Copy { get; private set; }

        public string CopyText
        {
            get { return _copyText; }
            set { Set(ref _copyText, value, "CopyText"); }
        }

        protected override Task Accept()
        {
            Shell.CloseDialog();
            return Task.FromResult(true);
        }
    }

    public sealed class AddAccountDialog : DialogViewModel
    {
        readonly Action<AccountAccess> _done;

        public AddAccountDialog(ShellViewModel shell, Action<AccountAccess> done)
            : base(shell, "添加账套", "添加")
        {
            _done = done;
            ReadOnly = true;
        }

        public string Account { get; set; }
        public bool ReadOnly { get; set; }

        public bool Writable
        {
            get { return !ReadOnly; }
            set { ReadOnly = !value; }
        }

        protected override Task Accept()
        {
            string[] parts = Texts.Split(Account);
            if (parts.Length != 1)
            {
                throw new ToolException("请填写一个账套号。");
            }
            _done(new AccountAccess { Account = parts[0], ReadOnly = ReadOnly });
            Shell.CloseDialog();
            return Task.FromResult(true);
        }
    }

    public sealed class AddClientDialog : DialogViewModel
    {
        readonly Action<string> _done;

        public AddClientDialog(ShellViewModel shell, string service, Action<string> done)
            : base(shell, "添加计算机", "添加")
        {
            Text = "允许该计算机访问 " + service + "。";
            _done = done;
        }

        public string Text { get; private set; }
        public string Address { get; set; }

        protected override Task Accept()
        {
            string[] parts = Texts.Split(Address);
            if (parts.Length != 1)
            {
                throw new ToolException("请填写一个 IP 地址。");
            }
            _done(parts[0]);
            Shell.CloseDialog();
            return Task.FromResult(true);
        }
    }

    public sealed class LoginDialog : DialogViewModel
    {
        readonly IBridgeCommands _bridge;
        string _success;

        public LoginDialog(ShellViewModel shell, IBridgeCommands bridge)
            : base(shell, "登录测试", "测试")
        {
            _bridge = bridge;
            CancelText = "关闭";
            Request = LoginRequest.Today();
        }

        public LoginRequest Request { get; private set; }

        public string Success
        {
            get { return _success; }
            set { Set(ref _success, value, "Success"); }
        }

        public override void Closed()
        {
            Request.Password = null;
        }

        protected override async Task Accept()
        {
            Success = null;
            Success = await Shell.Jobs.Run(delegate { return _bridge.LoginCheck(Request); });
        }
    }
}
