using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>服务器连接：U8 应用服务器地址与数据库连接配置。</summary>
    public sealed class DatabaseViewModel : PageViewModel
    {
        sealed class Loaded
        {
            public AppServerConnection AppServer;
            public DatabaseConnection Database;
        }

        AppServerConnection _appServer;
        DatabaseConnection _connection;
        DatabaseTest _test;
        bool _testing;

        public DatabaseViewModel(ShellViewModel shell)
            : base(shell, "服务器连接", "Service")
        {
            Func<bool> idle = delegate { return !Shell.Busy && !_testing; };
            ChangeAppServer = new Command(delegate { AskAppServer(); }, idle);
            UseLogin = new Command(delegate { AskLogin(); }, idle);
            Test = new Command(delegate { Forget(TestSaved()); }, idle);
            Restore = new Command(delegate { AskRestore(); }, idle);
            Script = new Command(delegate { Shell.Open(new GrantScriptDialog(Shell, Backend.Database, _connection.User)); });
        }

        public ICommand ChangeAppServer { get; private set; }
        public ICommand UseLogin { get; private set; }
        public ICommand Test { get; private set; }
        public ICommand Restore { get; private set; }
        public ICommand Script { get; private set; }

        public string AppServer
        {
            get { return _appServer == null || _appServer.Server == null ? "未能读取" : _appServer.Server; }
        }

        public bool Dedicated
        {
            get { return _connection != null && _connection.Dedicated; }
        }

        public string InUse
        {
            get { return Dedicated ? "专用账号 " + _connection.User : "使用 U8 登录的数据库连接"; }
        }

        public string UseLoginText
        {
            get { return Dedicated ? "更换账号或密码" : "改用专用账号"; }
        }

        public string Server
        {
            get { return _connection == null || _connection.Server == null ? "未能读取" : _connection.Server; }
        }

        public string ServerSource
        {
            get
            {
                if (_connection != null && _connection.ServerSpecified)
                {
                    return "单独指定";
                }
                return Dedicated ? "取自 U8 应用服务器" : "取自 U8 应用服务器，随登录测试一并验证";
            }
        }

        // 只显示与页面上当前设置对应的测试结果。
        DatabaseTest Current
        {
            get { return _test != null && _test.For(_connection) ? _test : null; }
        }

        public string TestText
        {
            get
            {
                if (_testing)
                {
                    return "正在逐个连接数据库";
                }
                return Current == null ? "本次启动后尚未测试"
                    : Current.Time.ToString("HH:mm", CultureInfo.InvariantCulture) + " " + Current.Report.Summary;
            }
        }

        public string TestState
        {
            get { return _testing ? "测试中" : Current == null ? "未测试" : Current.Report.Ok ? "通过" : "未通过"; }
        }

        public Level TestLevel
        {
            get { return _testing || Current == null ? Level.Neutral : Current.Report.Ok ? Level.Good : Level.Bad; }
        }

        public List<DatabaseState> Databases
        {
            get { return Current == null || _testing ? null : Current.Report.Databases; }
        }

        public bool HasDatabases
        {
            get { return Databases != null && Databases.Count > 0; }
        }

        public override bool Offered(Installation installation)
        {
            return installation != null && installation.HasBridge;
        }

        public override void Reset()
        {
            base.Reset();
            _appServer = null;
            _connection = null;
            _test = null;
        }

        protected override async Task Load()
        {
            if (_connection == null)
            {
                Status = Loading();
            }
            Backend backend = Backend;
            Loaded read = await Shell.Jobs.Run(delegate
            {
                return new Loaded { AppServer = backend.AppServer.Show(), Database = backend.Database.Show() };
            });
            if (backend != Backend)
            {
                return;
            }
            _appServer = read.AppServer;
            _connection = read.Database;
            Status = null;
            Shown();
        }

        void Shown()
        {
            Changed("AppServer", "Dedicated", "InUse", "UseLoginText", "Server", "ServerSource", "TestText", "TestState", "TestLevel", "Databases", "HasDatabases");
            CommandManager.InvalidateRequerySuggested();
        }

        public async Task TestSaved()
        {
            Backend backend = Backend;
            DatabaseConnection asked = _connection;
            Notice = null;
            _testing = true;
            Shown();
            try
            {
                DatabaseReport report = await Shell.Jobs.Run(delegate { return backend.Database.Test(null); });
                if (backend == Backend)
                {
                    _test = new DatabaseTest(report, asked, DateTime.Now);
                }
            }
            catch (Exception ex)
            {
                if (backend == Backend)
                {
                    _test = null;
                    Notice = new Notice(Level.Bad, Message(ex));
                }
            }
            finally
            {
                _testing = false;
                Shown();
            }
        }

        // 以下操作都记下发起时的安装；每次等待之后换了安装的，后面的步骤和提示一律丢掉。
        void AskAppServer()
        {
            Backend backend = Backend;
            Shell.Open(new AppServerDialog(Shell, backend.AppServer, _appServer,
                delegate(AppServerSave save) { Forget(AppServerSaved(backend, save)); },
                delegate(string message) { Forget(Finish(backend, new Notice(Level.Bad, message))); }));
        }

        async Task AppServerSaved(Backend backend, AppServerSave save)
        {
            if (backend != Backend)
            {
                return;
            }
            _test = null;
            await Reload();
            if (backend != Backend)
            {
                return;
            }
            if (!save.RestartRequired)
            {
                Notice = new Notice(Level.Good, "U8 应用服务器地址未变化，测试已通过。");
                return;
            }
            string done = save.DatabaseServerFollows
                ? "U8 应用服务器已保存，数据库服务器地址将随之更新。"
                : "U8 应用服务器已保存。";
            await OfferRestart(backend, done);
        }

        void AskLogin()
        {
            Backend backend = Backend;
            Shell.Open(new DatabaseLoginDialog(Shell, backend.Database, _connection,
                delegate(string user, DatabaseReport report) { Forget(Saved(backend, user, report)); },
                delegate(string message) { Forget(Finish(backend, new Notice(Level.Bad, message))); }));
        }

        async Task Saved(Backend backend, string user, DatabaseReport report)
        {
            if (backend != Backend)
            {
                return;
            }
            _test = null;
            await Reload();
            if (backend != Backend)
            {
                return;
            }
            // 保存命令的测试结果只在读回的正是刚保存的账号时显示。
            if (report != null && _connection != null && _connection.Dedicated && _connection.User == user)
            {
                _test = new DatabaseTest(report, _connection, DateTime.Now);
                Shown();
            }
            await OfferRestart(backend, "专用账号已保存。");
        }

        // 操作结束：重新读取本页后显示结果。保存或恢复被拒绝（例如设置刚被别处修改）也走这里。
        async Task Finish(Backend backend, Notice result)
        {
            if (backend != Backend)
            {
                return;
            }
            await Reload();
            if (backend == Backend)
            {
                Notice = result;
            }
        }

        void AskRestore()
        {
            Backend backend = Backend;
            string revision = _connection.Revision;
            Shell.Open(new ConfirmDialog(Shell, "恢复为 U8 连接", "恢复", "删除保存的专用账号和密码，U8 连接服务改用 U8 登录的数据库连接。",
                delegate { Forget(Clear(backend, revision)); }) { Danger = true });
        }

        // 执行改动系统的操作；失败时返回原因。
        async Task<string> Apply(string activity, Action work)
        {
            try
            {
                await Shell.Run(activity, delegate
                {
                    work();
                    return true;
                });
                return null;
            }
            catch (Exception ex)
            {
                return Message(ex);
            }
        }

        async Task Clear(Backend backend, string revision)
        {
            string refused = await Apply("正在恢复为 U8 连接", delegate { backend.Database.Clear(revision); });
            if (refused != null)
            {
                await Finish(backend, new Notice(Level.Bad, refused));
                return;
            }
            if (backend != Backend)
            {
                return;
            }
            _test = null;
            await Reload();
            await OfferRestart(backend, "已恢复为 U8 连接。");
        }

        // 连接设置在服务启动时读取。服务没有运行时不需要重新启动。
        async Task OfferRestart(Backend backend, string done)
        {
            if (backend != Backend)
            {
                return;
            }
            bool stopped = false;
            try
            {
                stopped = (await Shell.Jobs.Run(delegate { return backend.Services.Status(ServiceKind.Bridge); })).State == RunState.Stopped;
            }
            catch (ToolException)
            {
                // 读不到状态时照常提示重新启动。
            }
            if (backend != Backend)
            {
                return;
            }
            if (stopped)
            {
                Notice = new Notice(Level.Good, done + "下次启动 U8 连接服务时生效。");
                return;
            }
            Action ask = delegate
            {
                Shell.Open(new ConfirmDialog(Shell, "重新启动 U8 连接服务", "重新启动", done + "重新启动后生效。" + Texts.RestartEffect,
                    delegate { Forget(Restart(backend)); }));
            };
            Notice = new Notice(Level.Warn, done + "重新启动 U8 连接服务后生效。")
            {
                ActionText = "重新启动", Action = new Command(ask, delegate { return !Shell.Busy; })
            };
            ask();
        }

        async Task Restart(Backend backend)
        {
            string failed = await Apply("正在重新启动 U8 连接服务", delegate { backend.Services.Restart(ServiceKind.Bridge); });
            await Finish(backend, failed == null ? new Notice(Level.Good, "U8 连接服务已重新启动。") : new Notice(Level.Bad, failed));
        }
    }
}
