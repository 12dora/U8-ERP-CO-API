using System;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>接受 U8 的当前状态，附备注。</summary>
    public sealed class AcceptChangesDialog : DialogViewModel
    {
        const int LongestNote = 200;
        readonly Action<string> _done;

        public AcceptChangesDialog(ShellViewModel shell, Action<string> done)
            : base(shell, "接受当前状态", "接受")
        {
            _done = done;
        }

        public string Note { get; set; }

        protected override Task Accept()
        {
            string note = (Note ?? "").Trim();
            if (note.Length > LongestNote)
            {
                throw new ToolException("备注长度不可超过 " + LongestNote + " 个字符。");
            }
            Shell.CloseDialog();
            _done(note);
            return Task.FromResult(true);
        }
    }

    /// <summary>备份配置：密码输入两次，再选择保存位置。</summary>
    public sealed class BackupDialog : DialogViewModel
    {
        const int ShortestPassword = 10;
        readonly Action<string, string> _done;

        public BackupDialog(ShellViewModel shell, Action<string, string> done)
            : base(shell, "备份配置", "选择位置并备份")
        {
            _done = done;
        }

        public string Password { get; set; }
        public string Again { get; set; }

        public override void Closed()
        {
            Password = null;
            Again = null;
        }

        protected override Task Accept()
        {
            string password = Password ?? "";
            if (password.Length < ShortestPassword)
            {
                throw new ToolException("备份密码至少 " + ShortestPassword + " 个字符。");
            }
            if (password != Again)
            {
                throw new ToolException("两次输入的密码不一致。");
            }
            string name = "u8co-" + DateTime.Now.ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture) + ".u8co-backup";
            string file = Shell.Desktop.AskSave("保存备份", "配置备份|*.u8co-backup", name);
            if (file != null)
            {
                Shell.CloseDialog();
                _done(file, password);
            }
            return Task.FromResult(true);
        }
    }

    /// <summary>恢复配置：选文件、填密码，核对内容后再恢复。</summary>
    public sealed class RestoreDialog : DialogViewModel
    {
        readonly IMaintenance _maintenance;
        readonly Action<RestoreRequest> _done;
        BackupInfo _info;
        string _file;
        string _password;
        bool _keep = true;
        bool _confirmed;

        // 已显示的内容是按另一种「以上设置」读取的。
        bool _stale;

        public RestoreDialog(ShellViewModel shell, IMaintenance maintenance, Action<RestoreRequest> done)
            : base(shell, "恢复配置", "读取备份")
        {
            _maintenance = maintenance;
            _done = done;
            Width = WideWidth;
            Browse = new Command(delegate { File = Shell.Desktop.AskOpen("选择备份", "配置备份|*.u8co-backup") ?? File; });
        }

        public ICommand Browse { get; private set; }

        public string File
        {
            get { return _file; }
            set
            {
                Set(ref _file, value, "File");
                Info = null;
            }
        }

        public string Password
        {
            get { return _password; }
            set
            {
                _password = value;
                Info = null;
            }
        }

        public BackupInfo Info
        {
            get { return _info; }
            // 换了文件或密码时置空，要重新读取。
            private set
            {
                Set(ref _info, value, "Info");
                Confirmed = false;
                EnterAccepts = value == null;
                Danger = value != null;
                SetAcceptText(value == null ? "读取备份" : "恢复并重新启动");
                Changed("HasInfo", "EnterAccepts", "Danger");
            }
        }

        public bool HasInfo
        {
            get { return _info != null; }
        }

        /// <summary>保留本机的服务地址、端口和 U8 位置。改动后重新读取：放宽的限制随它变化。</summary>
        public bool Keep
        {
            get { return _keep; }
            set
            {
                if (value == _keep)
                {
                    return;
                }
                Set(ref _keep, value, "Keep");
                Changed("Replace");
                if (HasInfo)
                {
                    _stale = true;
                    if (!Working)
                    {
                        PageViewModel.Forget(Submit());
                    }
                }
            }
        }

        /// <summary>已核对列出的放宽项。</summary>
        public bool Confirmed
        {
            get { return _confirmed; }
            set { Set(ref _confirmed, value, "Confirmed"); }
        }

        public bool Replace
        {
            get { return !_keep; }
            set { Keep = !value; }
        }

        public override void Closed()
        {
            Password = null;
        }

        protected override async Task Accept()
        {
            if (string.IsNullOrEmpty(File))
            {
                throw new ToolException("请选择备份文件。");
            }
            if (Info == null || _stale)
            {
                await Read();
                return;
            }
            if (Info.HasWidening && !Confirmed)
            {
                throw new ToolException("请核对放宽的限制并勾选确认。");
            }
            RestoreRequest request = Request();
            request.ConfirmWidening = Info.HasWidening;
            Shell.CloseDialog();
            _done(request);
        }

        // 读取期间又改了选择时，按最后的选择再读一次。
        async Task Read()
        {
            RestoreRequest request;
            BackupInfo info;
            do
            {
                request = Request();
                info = await Shell.Jobs.Run(delegate { return _maintenance.Inspect(request); });
            }
            while (request.KeepMachineSettings != Keep);
            if (request.File == File && request.Password == Password)
            {
                Info = info;
                _stale = false;
            }
        }

        RestoreRequest Request()
        {
            return new RestoreRequest { File = File, Password = Password, KeepMachineSettings = Keep };
        }
    }
}
