using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>步骤条上的一步。</summary>
    public sealed class GuideStep
    {
        public GuideStep(int number, string title, int current)
        {
            Number = number.ToString(CultureInfo.InvariantCulture);
            Title = title;
            Done = number < current;
            Current = number == current;
        }

        public string Number { get; private set; }
        public string Title { get; private set; }
        public bool Done { get; private set; }
        public bool Current { get; private set; }
    }

    /// <summary>「开始使用」：测试登录、读取一张单据、复制调用示例。输入的内容只在对话框打开期间保留。</summary>
    public sealed class GuideDialog : DialogViewModel
    {
        const int LoginStep = 1;
        const int ReadStep = 2;
        const int ExampleStep = 3;
        const int PowerShellTab = 0;
        const int CurlTab = 1;
        const int CSharpTab = 2;
        const double GuideWidth = 720;
        const string ReadText = "读取最近一张";
        const string DocsPage = "https://12dora.github.io/U8-ERP-CO-API/guide/quickstart.html";

        readonly Backend _backend;
        readonly CancellationTokenSource _closed = new CancellationTokenSource();
        int _step = LoginStep;
        string _loginText;
        string _address;
        string _key;
        string _docsText = "打开接口文档";
        GuideType _type;
        GuideDocument _document;
        GuideCall _call;
        string _addressHint;
        int _language;

        public GuideDialog(ShellViewModel shell)
            : base(shell, "开始使用", "测试")
        {
            Width = GuideWidth;
            CancelText = "关闭";
            _backend = shell.Backend;
            Types = GuideType.All();
            _type = Types[0];
            Login = LoginRequest.Today();
            Back = new Command(delegate { Go(_step - 1); }, delegate { return !Working; });
            Keys = new Command(delegate { Shell.Show<KeysViewModel>(); }, delegate { return !Working; });
            ConnectLinux = new Command(delegate { Shell.Show<AccessViewModel>().OpenLinuxConnect(null); }, delegate { return !Working && !Shell.Busy; });
            Export = new Command(delegate { Shell.Show<AccessViewModel>().ExportConnection.Execute(null); }, delegate { return !Working && !Shell.Busy; });
            Docs = new Command(OpenDocs);
            SetAcceptText(StepText());
            PageViewModel.Forget(FillAddress());
        }

        public LoginRequest Login { get; private set; }
        public GuideType[] Types { get; private set; }
        public ICommand Back { get; private set; }
        public ICommand Keys { get; private set; }
        public ICommand ConnectLinux { get; private set; }
        public ICommand Export { get; private set; }
        public ICommand Docs { get; private set; }

        public GuideStep[] Steps
        {
            get { return new GuideStep[] { new GuideStep(LoginStep, "测试登录", _step), new GuideStep(ReadStep, "读取单据", _step), new GuideStep(ExampleStep, "复制调用示例", _step) }; }
        }

        public bool OnLogin
        {
            get { return _step == LoginStep; }
        }

        public bool OnRead
        {
            get { return _step == ReadStep; }
        }

        public bool OnExample
        {
            get { return _step == ExampleStep; }
        }

        public bool CanGoBack
        {
            get { return _step > LoginStep; }
        }

        public bool HasApi
        {
            get { return _backend.Installation.HasApi; }
        }

        public bool NoApi
        {
            get { return !HasApi; }
        }

        public bool NoBridge
        {
            get { return !_backend.Installation.HasBridge; }
        }

        /// <summary>登录检查的结果；没有检查时为 null。</summary>
        public string LoginText
        {
            get { return _loginText; }
        }

        public GuideType Type
        {
            get { return _type; }
            set
            {
                _type = value;
                Forget();
            }
        }

        public string Address
        {
            get { return _address; }
            set
            {
                Set(ref _address, value, "Address");
                Forget();
            }
        }

        public string AddressHint
        {
            get { return _addressHint; }
        }

        public string Key
        {
            get { return _key; }
            set
            {
                _key = value;
                Forget();
            }
        }

        public GuideDocument Document
        {
            get { return _document; }
        }

        public bool PowerShell
        {
            get { return _language == PowerShellTab; }
            set { Use(value, PowerShellTab); }
        }

        public bool Curl
        {
            get { return _language == CurlTab; }
            set { Use(value, CurlTab); }
        }

        public bool CSharp
        {
            get { return _language == CSharpTab; }
            set { Use(value, CSharpTab); }
        }

        public string ExampleHint
        {
            get
            {
                if (PowerShell)
                {
                    return "适用于 PowerShell 5.1 和 7。粘贴后按回车运行，按提示输入密钥和密码，输入时不显示。";
                }
                return Curl ? "适用于 bash（Linux、macOS、Git Bash）。粘贴后按回车运行，按提示输入密钥和密码，输入时不显示。"
                    : "适用于 .NET Framework 4.8 和 .NET 8 控制台程序，运行时输入密钥和密码。.NET Framework 项目须引用 System.Net.Http。";
            }
        }

        public string Example
        {
            get
            {
                if (_call == null)
                {
                    return null;
                }
                return PowerShell ? GuideExamples.PowerShell(_call) : Curl ? GuideExamples.Curl(_call) : GuideExamples.CSharp(_call);
            }
        }

        public string DocsText
        {
            get { return _docsText; }
        }

        protected override bool CanCancel
        {
            get { return true; }
        }

        public override void Closed()
        {
            _closed.Cancel();
            Login.Password = null;
            _key = null;
        }

        protected override Task Accept()
        {
            return OnLogin ? TestLogin() : OnRead ? Read() : CopyExample();
        }

        async Task TestLogin()
        {
            Forget();
            _loginText = null;
            if (NoBridge)
            {
                RequireLogin();
            }
            else
            {
                IBridgeCommands bridge = _backend.Bridge;
                LoginRequest login = Login.Copy();
                string text = await Shell.Jobs.Run(delegate { return bridge.LoginCheck(login); });
                if (_closed.IsCancellationRequested)
                {
                    return;
                }
                _loginText = text;
            }
            Go(ReadStep);
        }

        void RequireLogin()
        {
            foreach (string text in new string[] { Login.Account, Login.Year, Login.Date, Login.Operator, Login.Password })
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    throw new ToolException("请填写账套号、年度、登录日期、操作员编码和密码。");
                }
            }
        }

        async Task Read()
        {
            if (_document != null)
            {
                Go(ExampleStep);
                return;
            }
            string address = GuideCall.Address(Address);
            string key = (Key ?? "").Trim();
            if (key.Length == 0)
            {
                throw new ToolException("请填写调用方密钥。");
            }
            GuideType type = _type;
            LoginRequest login = Login.Copy();
            IApiCaller caller = _backend.Caller;
            CancellationToken closed = _closed.Token;
            GuideCall load = null;
            GuideDocument document = await Shell.Jobs.Run(delegate
            {
                GuideCall newest = GuideCall.Newest(address, login, type);
                GuideFound found = GuideReplies.Found(caller.Post(newest.Url, key, newest.Body(login.Password), closed), type);
                load = GuideCall.Load(address, login, type, found.Id);
                return GuideReplies.Document(caller.Post(load.Url, key, load.Body(login.Password), closed), type, found);
            });
            if (closed.IsCancellationRequested)
            {
                return;
            }
            _call = load;
            Show(document);
        }

        Task CopyExample()
        {
            if (!Shell.Desktop.Copy(Example))
            {
                throw new ToolException("复制失败，请重试。");
            }
            SetAcceptText("已复制");
            return Task.FromResult(true);
        }

        void Use(bool chosen, int language)
        {
            if (chosen)
            {
                _language = language;
                SetAcceptText(StepText());
                Changed("PowerShell", "Curl", "CSharp", "Example", "ExampleHint");
            }
        }

        // 改动任何输入后，读到的单据和示例不再有效。
        void Forget()
        {
            _call = null;
            Show(null);
        }

        void Show(GuideDocument document)
        {
            _document = document;
            SetAcceptText(StepText());
            Changed("Document", "Example");
        }

        void Go(int step)
        {
            _step = step;
            Error = null;
            SetAcceptText(StepText());
            Changed("Steps", "OnLogin", "OnRead", "OnExample", "CanGoBack", "LoginText");
        }

        string StepText()
        {
            if (OnLogin)
            {
                return NoBridge ? "下一步" : "测试登录";
            }
            return OnExample ? "复制" : _document == null ? ReadText : "下一步";
        }

        void OpenDocs()
        {
            if (!Shell.Desktop.OpenPage(DocsPage))
            {
                _docsText = "打开失败，请重试";
                Changed("DocsText");
            }
        }

        // 本机的 API 服务地址；读不出来时由用户填写。
        async Task FillAddress()
        {
            if (!HasApi)
            {
                return;
            }
            IApiInfo api = _backend.Api;
            try
            {
                string address = GuideCall.Suggested(await Shell.Jobs.Run(delegate { return api.Listen(); }));
                if (string.IsNullOrEmpty(Address))
                {
                    Address = address;
                }
            }
            catch (Exception)
            {
                _addressHint = "未能读取本机 API 服务地址，请手动填写。";
                Changed("AddressHint");
            }
        }
    }
}
