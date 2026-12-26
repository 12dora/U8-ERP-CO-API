using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    public sealed class OidcRow : Observable
    {
        readonly OidcViewModel _page;
        bool _unreachable;
        bool _testing;

        public OidcRow(OidcViewModel page, OidcEntry entry)
        {
            _page = page;
            Entry = entry;
            Func<bool> idle = delegate { return !page.Shell.Busy; };
            Test = new Command(delegate { PageViewModel.Forget(RunTest()); }, delegate { return !_testing; });
            Edit = new Command(delegate { page.AskEdit(entry); }, idle);
            Toggle = new Command(delegate { page.Toggle(entry); }, idle);
            Delete = new Command(delegate { page.AskDelete(entry); }, idle);
        }

        public OidcEntry Entry { get; private set; }
        public ICommand Test { get; private set; }
        public ICommand Edit { get; private set; }
        public ICommand Toggle { get; private set; }
        public ICommand Delete { get; private set; }

        public bool Editable
        {
            get { return !Entry.FromEnvironment; }
        }

        public string ToggleText
        {
            get { return Entry.Disabled ? "启用" : "停用"; }
        }

        public string StateText
        {
            get { return _testing ? "测试中" : Entry.Disabled ? "已停用" : _unreachable ? "无法连接" : "有效"; }
        }

        public Level Level
        {
            get { return _testing || Entry.Disabled ? Level.Neutral : _unreachable ? Level.Bad : Level.Good; }
        }

        async Task RunTest()
        {
            SetState(true, _unreachable);
            bool good = await _page.Test(Entry);
            SetState(false, !good);
        }

        void SetState(bool testing, bool unreachable)
        {
            _testing = testing;
            _unreachable = unreachable;
            Changed("StateText", "Level");
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public sealed class OidcViewModel : PageViewModel
    {
        List<OidcRow> _rows;
        IList<OidcPreset> _presets;

        public OidcViewModel(ShellViewModel shell)
            : base(shell, "统一登录", "Person")
        {
            Func<bool> idle = delegate { return !Shell.Busy; };
            Add = new Command(delegate { Shell.Open(new OidcDialog(Shell, Backend.Oidc, _presets, null, Saved)); }, idle);
            TestToken = new Command(delegate { Shell.Open(new TestTokenDialog(Shell, Backend.Oidc)); }, idle);
        }

        public ICommand Add { get; private set; }
        public ICommand TestToken { get; private set; }

        public List<OidcRow> Rows
        {
            get { return _rows; }
        }

        public override void Reset()
        {
            base.Reset();
            _rows = null;
        }

        protected override async Task Load()
        {
            Backend backend = Backend;
            if (!backend.Installation.HasApi)
            {
                Show(null, new PageStatus("Person", "本机没有安装 API 服务", "统一登录在安装 API 服务的计算机上设置。"));
                return;
            }
            if (_rows == null)
            {
                Show(null, Loading());
            }
            IList<OidcEntry> list = await Shell.Jobs.Run(delegate { return backend.Oidc.List(); });
            _presets = _presets ?? await Shell.Jobs.Run(delegate { return backend.Oidc.Presets(); });
            if (backend != Backend)
            {
                return;
            }
            List<OidcRow> rows = new List<OidcRow>();
            foreach (OidcEntry entry in list)
            {
                rows.Add(new OidcRow(this, entry));
            }
            Show(rows, rows.Count > 0 ? null : new PageStatus("Person", "还没有身份提供方", "已有统一登录系统时使用；没有时用调用方密钥即可。")
            {
                ActionText = "添加提供方", Action = Add, Primary = true
            });
        }

        void Show(List<OidcRow> rows, PageStatus status)
        {
            _rows = rows;
            Status = status;
            Changed("Rows");
        }

        async Task Saved(string text, string warning)
        {
            await Reload();
            Notice = Done(text, warning);
        }

        public async Task<bool> Test(OidcEntry entry)
        {
            IOidcCommands commands = Backend.Oidc;
            OidcResult result;
            try
            {
                result = await Shell.Jobs.Run(delegate { return commands.Discover(entry.Issuer); });
            }
            catch (Exception ex)
            {
                result = new OidcResult { Text = Message(ex) };
            }
            Notice = new Notice(result.Level, entry.Name + "：" + result.Text);
            return result.Good;
        }

        public void AskEdit(OidcEntry entry)
        {
            Shell.Open(new OidcDialog(Shell, Backend.Oidc, _presets, entry, Saved));
        }

        public void Toggle(OidcEntry entry)
        {
            IOidcCommands commands = Backend.Oidc;
            string name = entry.Name;
            if (entry.Disabled)
            {
                Forget(Change("正在启用身份提供方", delegate { return commands.SetDisabled(name, false); }, "已启用「" + name + "」。"));
                return;
            }
            Shell.Open(new ConfirmDialog(Shell, "停用身份提供方", "停用", "停用后，使用「" + name + "」令牌的调用会被拒绝。需要时可以重新启用。",
                delegate { Forget(Change("正在停用身份提供方", delegate { return commands.SetDisabled(name, true); }, "已停用「" + name + "」。")); }) { Danger = true });
        }

        public void AskDelete(OidcEntry entry)
        {
            IOidcCommands commands = Backend.Oidc;
            string name = entry.Name;
            Shell.Open(new ConfirmDialog(Shell, "删除身份提供方", "删除", "删除后，使用「" + name + "」令牌的调用会被拒绝。删除不能撤销。",
                delegate { Forget(Change("正在删除身份提供方", delegate { return commands.Delete(name); }, "已删除「" + name + "」。")); }) { Danger = true });
        }
    }
}
