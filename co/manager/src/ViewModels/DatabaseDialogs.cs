using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>填写专用账号：可以先测试；保存时命令再测试一次，只缺权限时可以仍然保存。</summary>
    public sealed class DatabaseLoginDialog : DialogViewModel
    {
        readonly IDatabaseCommands _database;
        readonly string _revision;
        readonly Action<string, DatabaseReport> _saved;
        readonly Action<string> _conflict;
        DatabaseReport _report;
        string _user;
        string _password;
        string _server;
        bool _canForce;

        public DatabaseLoginDialog(ShellViewModel shell, IDatabaseCommands database, DatabaseConnection current, Action<string, DatabaseReport> saved,
            Action<string> conflict)
            : base(shell, "专用账号", "保存")
        {
            Width = WideWidth;
            _database = database;
            _revision = current.Revision;
            _saved = saved;
            _conflict = conflict;
            _user = current.User;
            _server = current.Server;
            Func<bool> idle = delegate { return !Working; };
            Test = new Command(delegate { PageViewModel.Forget(Perform(TestTyped)); }, idle);
            Force = new Command(delegate { PageViewModel.Forget(Perform(delegate { return Store(true); })); }, idle);
        }

        public ICommand Test { get; private set; }
        public ICommand Force { get; private set; }

        public string User
        {
            get { return _user; }
            set
            {
                Set(ref _user, value, "User");
                Show(null, false);
            }
        }

        public string Password
        {
            get { return _password; }
            set
            {
                _password = value;
                Show(null, false);
            }
        }

        public string Server
        {
            get { return _server; }
            set
            {
                Set(ref _server, value, "Server");
                Show(null, false);
            }
        }

        public DatabaseReport Report
        {
            get { return _report; }
        }

        public bool CanForce
        {
            get { return _canForce; }
        }

        public Level Level
        {
            get { return _report == null ? Level.Neutral : _report.Ok ? Level.Good : Level.Bad; }
        }

        public override void Closed()
        {
            Password = null;
        }

        // 结果只对应测试时填写的账号、密码和服务器，改了就清掉。
        void Show(DatabaseReport report, bool canForce)
        {
            _report = report;
            _canForce = canForce;
            Changed("Report", "CanForce", "Level");
        }

        DatabaseLogin Typed()
        {
            return new DatabaseLogin { User = _user, Password = _password, Server = _server };
        }

        async Task TestTyped()
        {
            DatabaseLogin login = Typed();
            Show(null, false);
            Show(await Shell.Jobs.Run(delegate { return _database.Test(login); }), false);
        }

        protected override Task Accept()
        {
            return Store(false);
        }

        async Task Store(bool force)
        {
            DatabaseLogin login = Typed();
            Show(null, false);
            DatabaseSave result;
            try
            {
                result = await Shell.Run("正在保存数据库连接", delegate { return _database.Save(login, _revision, force); });
            }
            catch (ToolException ex)
            {
                if (ex.Code != DatabaseJson.Conflict)
                {
                    throw;
                }
                Shell.CloseDialog();
                _conflict(ex.Message);
                return;
            }
            if (result.Saved)
            {
                Shell.CloseDialog();
                _saved((login.User ?? "").Trim(), result.Report);
                return;
            }
            Show(result.Report, !force && result.Report.Forceable);
        }
    }

    /// <summary>给数据库管理员的授权脚本。脚本里不含密码。</summary>
    public sealed class GrantScriptDialog : DialogViewModel
    {
        readonly IDatabaseCommands _database;
        GrantScript _script;
        string _user;
        string _copyText = "复制";
        string _savedTo;

        public GrantScriptDialog(ShellViewModel shell, IDatabaseCommands database, string user)
            : base(shell, "生成授权脚本", "生成")
        {
            Width = WideWidth;
            CancelText = "关闭";
            _database = database;
            _user = user;
            Copy = new Command(delegate { CopyText = Shell.Desktop.Copy(Script) ? "已复制" : "重试"; });
            SaveAs = new Command(delegate { PageViewModel.Forget(Perform(Save)); }, delegate { return !Working; });
        }

        public ICommand Copy { get; private set; }
        public ICommand SaveAs { get; private set; }

        public string User
        {
            get { return _user; }
            set
            {
                Set(ref _user, value, "User");
                Show(null);
            }
        }

        public string Script
        {
            get { return _script == null ? null : _script.Text; }
        }

        public string CopyText
        {
            get { return _copyText; }
            set { Set(ref _copyText, value, "CopyText"); }
        }

        public string SavedTo
        {
            get { return _savedTo; }
        }

        // 换了登录名后旧脚本不能再复制。
        void Show(GrantScript script)
        {
            _script = script;
            _savedTo = null;
            CopyText = "复制";
            Changed("Script", "SavedTo");
        }

        protected override async Task Accept()
        {
            string user = _user;
            Show(null);
            Show(await Shell.Jobs.Run(delegate { return _database.Script(user); }));
        }

        Task Save()
        {
            string file = Shell.Desktop.AskSave("保存授权脚本", "SQL 脚本|*.sql", _script.FileName);
            if (file != null)
            {
                _database.SaveScript(file, _script.Text);
                _savedTo = "已保存到 " + file;
                Changed("SavedTo");
            }
            return Task.FromResult(true);
        }
    }
}
