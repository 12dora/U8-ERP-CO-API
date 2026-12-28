using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>更改并测试 U8 应用服务器：先验证登录和账套数据库连通，通过后方可保存。</summary>
    public sealed class AppServerDialog : DialogViewModel
    {
        readonly IAppServerCommands _appServer;
        readonly string _revision;
        readonly Action<AppServerSave> _saved;
        readonly Action<string> _conflict;
        AppServerReport _report;
        string _server;
        string _account;
        string _year;
        string _operator;
        string _password;

        public AppServerDialog(ShellViewModel shell, IAppServerCommands appServer, AppServerConnection current,
            Action<AppServerSave> saved, Action<string> conflict)
            : base(shell, "U8 应用服务器", "保存")
        {
            Width = WideWidth;
            _appServer = appServer;
            _revision = current.Revision;
            _saved = saved;
            _conflict = conflict;
            _server = current.Server;
            _year = DateTime.Today.Year.ToString(CultureInfo.InvariantCulture);
            DatabaseServerFollows = current.DatabaseServerFollows;
            Test = new Command(delegate { PageViewModel.Forget(Perform(TestTyped)); }, delegate { return !Working; });
        }

        public ICommand Test { get; private set; }
        public bool DatabaseServerFollows { get; private set; }

        public string Server
        {
            get { return _server; }
            set
            {
                Set(ref _server, value, "Server");
                Show(null);
            }
        }

        public string Account
        {
            get { return _account; }
            set
            {
                Set(ref _account, value, "Account");
                Show(null);
            }
        }

        public string Year
        {
            get { return _year; }
            set
            {
                Set(ref _year, value, "Year");
                Show(null);
            }
        }

        public string Operator
        {
            get { return _operator; }
            set
            {
                Set(ref _operator, value, "Operator");
                Show(null);
            }
        }

        public string Password
        {
            get { return _password; }
            set
            {
                _password = value;
                Show(null);
            }
        }

        public AppServerReport Report
        {
            get { return _report; }
        }

        public Level Level
        {
            get { return _report == null ? Level.Neutral : _report.Ok ? Level.Good : Level.Bad; }
        }

        public override void Closed()
        {
            Password = null;
        }

        // 结果仅对应当前输入，任意字段修改后立即清除。
        void Show(AppServerReport report)
        {
            _report = report;
            Changed("Report", "Level");
        }

        AppServerTest Typed()
        {
            return new AppServerTest
            {
                Server = _server,
                Account = _account,
                Year = _year,
                Operator = _operator,
                Password = _password
            };
        }

        async Task TestTyped()
        {
            AppServerTest request = Typed();
            Show(null);
            Show(await Shell.Jobs.Run(delegate { return _appServer.Test(request); }));
        }

        protected override async Task Accept()
        {
            AppServerTest request = Typed();
            Show(null);
            AppServerSave result;
            try
            {
                result = await Shell.Run("正在保存 U8 应用服务器", delegate { return _appServer.Save(request, _revision); });
            }
            catch (ToolException ex)
            {
                if (ex.Code != AppServerJson.Conflict)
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
                _saved(result);
                return;
            }
            Show(result.Report);
        }
    }
}
