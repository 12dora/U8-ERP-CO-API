using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>添加或编辑一个身份提供方。</summary>
    public sealed class OidcDialog : DialogViewModel
    {
        readonly IOidcCommands _commands;
        readonly Func<string, string, Task> _done;
        readonly OidcEntry _before;
        OidcPreset _preset;
        OidcResult _found;
        bool _reading;

        public OidcDialog(ShellViewModel shell, IOidcCommands commands, IList<OidcPreset> presets, OidcEntry entry, Func<string, string, Task> done)
            : base(shell, entry == null ? "添加身份提供方" : "编辑身份提供方", entry == null ? "添加" : "保存")
        {
            _commands = commands;
            _done = done;
            _before = entry;
            Entry = entry == null ? new OidcEntry() : entry.Copy();
            Presets = presets;
            Width = WideWidth;
            Discover = new Command(delegate { PageViewModel.Forget(ReadProvider()); }, delegate { return !_reading; });
            if (entry == null && presets.Count > 0)
            {
                Preset = presets[0];
            }
        }

        public OidcEntry Entry { get; private set; }
        public IList<OidcPreset> Presets { get; private set; }
        public ICommand Discover { get; private set; }
        public bool More { get; set; }

        /// <summary>类型只用来带出写法，不保存；编辑时不显示。</summary>
        public bool ShowPreset
        {
            get { return _before == null; }
        }

        public OidcPreset Preset
        {
            get { return _preset; }
            set
            {
                if (value == null || !Set(ref _preset, value, "Preset"))
                {
                    return;
                }
                Entry.Read = value.Start.Read;
                Entry.Write = value.Start.Write;
                Entry.Mgmt = value.Start.Mgmt;
                Entry.RolesClaim = value.Start.RolesClaim;
                Rights = (int)value.Start.Rights;
                Changed("IssuerHint", "AudienceHint", "PresetHint");
                RefreshEntry();
            }
        }

        public string IssuerHint
        {
            get { return _preset == null || string.IsNullOrEmpty(_preset.IssuerPattern) ? "https://" : _preset.IssuerPattern; }
        }

        public string AudienceHint
        {
            get { return _preset == null || string.IsNullOrEmpty(_preset.AudiencePattern) ? "例如 u8co-api" : _preset.AudiencePattern; }
        }

        public string PresetHint
        {
            get { return _preset == null ? null : _preset.Hint; }
        }

        /// <summary>下拉框的序号，对应 RightsKind。</summary>
        public int Rights
        {
            get { return (int)Entry.Rights; }
            set
            {
                Entry.Rights = (RightsKind)value;
                Changed("Rights", "ByRole", "RightsHint");
            }
        }

        public bool ByRole
        {
            get { return Entry.Rights == RightsKind.Role; }
        }

        public string RightsHint
        {
            get
            {
                switch (Entry.Rights)
                {
                    case RightsKind.Scope:
                        return "填写令牌范围的名称，不填表示不给这项权限";
                    case RightsKind.Role:
                        return "填写角色的名称，不填表示不给这项权限";
                    default:
                        return "填写声明的名称，令牌中该声明为 true 时有权限";
                }
            }
        }

        public bool AllAccounts
        {
            get { return Entry.AccountsFrom == AccountsKind.All; }
            set { SetAccounts(value, AccountsKind.All); }
        }

        public bool ListedAccounts
        {
            get { return Entry.AccountsFrom == AccountsKind.Listed; }
            set { SetAccounts(value, AccountsKind.Listed); }
        }

        public bool TokenAccounts
        {
            get { return Entry.AccountsFrom == AccountsKind.Token; }
            set { SetAccounts(value, AccountsKind.Token); }
        }

        /// <summary>读取配置的结果。</summary>
        public OidcResult Found
        {
            get { return _found; }
            private set { Set(ref _found, value, "Found"); }
        }

        public string DiscoverText
        {
            get { return _reading ? "正在读取" : "读取配置"; }
        }

        void SetAccounts(bool on, AccountsKind kind)
        {
            if (on)
            {
                Entry.AccountsFrom = kind;
                Changed("AllAccounts", "ListedAccounts", "TokenAccounts");
            }
        }

        async Task ReadProvider()
        {
            SetReading(true);
            Found = null;
            string issuer = (Entry.Issuer ?? "").Trim();
            try
            {
                Found = await Shell.Jobs.Run(delegate { return _commands.Discover(issuer); });
            }
            catch (Exception ex)
            {
                Found = new OidcResult { Text = PageViewModel.Message(ex) };
            }
            if (Found.Good && Found.Issuer != null)
            {
                Entry.Issuer = Found.Issuer;
                RefreshEntry();
            }
            SetReading(false);
        }

        // Entry 本身不发通知，换成副本让各输入框重新取值。
        void RefreshEntry()
        {
            Entry = Entry.Copy();
            Changed("Entry");
        }

        void SetReading(bool value)
        {
            _reading = value;
            Changed("DiscoverText");
            CommandManager.InvalidateRequerySuggested();
        }

        protected override async Task Accept()
        {
            OidcEntry entry = Entry;
            string warning = await Shell.Jobs.Run(delegate { return _before == null ? _commands.Add(entry) : _commands.Update(_before, entry); });
            Shell.CloseDialog();
            await _done((_before == null ? "已添加「" : "已保存「") + (entry.Name ?? "").Trim() + "」。", warning);
        }
    }

    /// <summary>核对一个令牌。令牌只经标准输入交给命令，关闭对话框时清除。</summary>
    public sealed class TestTokenDialog : DialogViewModel
    {
        readonly IOidcCommands _commands;
        OidcResult _result;
        string _token;

        public TestTokenDialog(ShellViewModel shell, IOidcCommands commands)
            : base(shell, "测试令牌", "测试")
        {
            _commands = commands;
            CancelText = "关闭";
            EnterAccepts = false;
            Width = WideWidth;
        }

        public string Token
        {
            get { return _token; }
            set { Set(ref _token, value, "Token"); }
        }

        public OidcResult Result
        {
            get { return _result; }
            private set { Set(ref _result, value, "Result"); }
        }

        public override void Closed()
        {
            Token = null;
            Result = null;
        }

        protected override async Task Accept()
        {
            Result = null;
            string token = (Token ?? "").Trim();
            Result = await Shell.Jobs.Run(delegate { return _commands.TestToken(token); });
        }
    }
}
