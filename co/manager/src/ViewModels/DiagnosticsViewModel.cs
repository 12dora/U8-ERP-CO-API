using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>诊断页的一项检查及其最近一次结果。</summary>
    public sealed class CheckRow : Observable
    {
        readonly ShellViewModel _shell;
        readonly Func<IList<CheckItem>> _work;
        bool _running;
        bool _open;

        public CheckRow(ShellViewModel shell, string icon, string name, string text, Func<IList<CheckItem>> work)
        {
            _shell = shell;
            _work = work;
            Icon = icon;
            Name = name;
            About = text;
            Items = new List<CheckItem>();
            Run = new Command(delegate { PageViewModel.Forget(Execute()); }, delegate { return !_running; });
        }

        /// <summary>结果不是正常时可以做的事；没有为 null。</summary>
        public string ActionText { get; set; }
        public ICommand Action { get; set; }

        public bool HasAction
        {
            get { return Action != null && Level == Level.Warn; }
        }

        public string Icon { get; private set; }
        public string Name { get; private set; }
        public string About { get; private set; }
        public ICommand Run { get; private set; }
        public IList<CheckItem> Items { get; private set; }

        public string Text
        {
            get { return Items.Count == 0 ? About : Texts.Summary(Items); }
        }

        public Level Level
        {
            get { return _running ? Level.Neutral : Texts.Worst(Items); }
        }

        public string LevelText
        {
            get { return _running ? "检查中" : Texts.CheckLevel(Level); }
        }

        public bool HasItems
        {
            get { return Items.Count > 0; }
        }

        public bool Open
        {
            get { return _open; }
            set
            {
                Set(ref _open, value, "Open");
                Changed("OpenText");
            }
        }

        public string OpenText
        {
            get { return _open ? "收起" : "查看结果"; }
        }

        public async Task Execute()
        {
            SetRunning(true);
            try
            {
                Items = await _shell.Jobs.Run(_work);
            }
            catch (Exception ex)
            {
                Items = new CheckItem[] { new CheckItem("检查未完成", Level.Bad, PageViewModel.Message(ex)) };
            }
            Open = Texts.Worst(Items) > Level.Good;
            SetRunning(false);
        }

        void SetRunning(bool value)
        {
            _running = value;
            Changed("Items", "HasItems", "Text", "Level", "LevelText", "HasAction");
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public sealed class DiagnosticsViewModel : PageViewModel
    {
        // 公开仓库的兼容报告议题表单。
        const string CompatIssuePage = "https://github.com/12dora/U8-ERP-CO-API/issues/new?template=compatibility_report.yml";

        List<CheckRow> _checks;

        public DiagnosticsViewModel(ShellViewModel shell)
            : base(shell, "诊断", "Pulse")
        {
            RunAll = new Command(delegate { Forget(CheckAll()); });
            Login = new Command(delegate { Shell.Open(new LoginDialog(Shell, Backend.Bridge)); });
            Func<bool> idle = delegate { return !Shell.Busy; };
            Export = new Command(AskExport, idle);
            Compat = new Command(AskCompat, idle);
            RotateSecret = new Command(AskRotate, idle);
            Backup = new Command(delegate { Shell.Open(new BackupDialog(Shell, StartBackup)); }, idle);
            Restore = new Command(delegate { Shell.Open(new RestoreDialog(Shell, Backend.Maintenance, StartRestore)); }, idle);
            OpenLogs = new Command(delegate { Forget(ShowLogs()); });
        }

        public ICommand RunAll { get; private set; }
        public ICommand Login { get; private set; }
        public ICommand Export { get; private set; }
        public ICommand Compat { get; private set; }
        public ICommand RotateSecret { get; private set; }
        public ICommand Backup { get; private set; }
        public ICommand Restore { get; private set; }
        public ICommand OpenLogs { get; private set; }

        public List<CheckRow> Checks
        {
            get { return _checks; }
        }

        public bool HasChecks
        {
            get { return _checks != null && _checks.Count > 0; }
        }

        public bool HasBridge
        {
            get { return Backend != null && Backend.Installation.HasBridge; }
        }

        public override bool Offered(Installation installation)
        {
            return true;
        }

        public override void Reset()
        {
            base.Reset();
            _checks = null;
        }

        protected override Task Load()
        {
            if (_checks == null)
            {
                _checks = Rows(Backend);
            }
            Status = null;
            Changed("Checks", "HasChecks", "HasBridge");
            return Task.FromResult(true);
        }

        List<CheckRow> Rows(Backend backend)
        {
            List<CheckRow> rows = new List<CheckRow>();
            if (backend.Installation.HasBridge)
            {
                rows.Add(new CheckRow(Shell, "Computer", "运行环境", "系统组件、U8 程序和服务器地址", backend.Bridge.CheckHost));
                rows.Add(new CheckRow(Shell, "Settings", "U8 连接服务配置", "配置文件是否有效", backend.Bridge.CheckConfig));
                rows.Add(new CheckRow(Shell, "Blocks", "U8 组件", "本机 U8 组件与接口程序是否匹配", backend.Bridge.CheckComponents));
                rows.Add(Changes(backend));
            }
            if (backend.Installation.HasApi)
            {
                rows.Add(new CheckRow(Shell, "Globe", "API 服务配置", "配置文件是否有效", backend.Api.CheckConfig));
            }
            return rows;
        }

        CheckRow Changes(Backend backend)
        {
            CheckRow row = null;
            row = new CheckRow(Shell, "Refresh", "U8 变更检查", "U8 安装补丁或升级后，与上次接受状态的差异", backend.Maintenance.CheckChanges)
            {
                ActionText = "接受当前状态",
                Action = new Command(delegate { Shell.Open(new AcceptChangesDialog(Shell, delegate(string note) { Forget(Accept(row, note)); })); },
                    delegate { return !Shell.Busy; })
            };
            return row;
        }

        public async Task Accept(CheckRow row, string note)
        {
            IMaintenance maintenance = Backend.Maintenance;
            await Change("正在接受 U8 的当前状态", delegate { maintenance.AcceptChanges(note); }, "已接受 U8 当前状态，作为后续比较的基准。");
            if (Notice.Level == Level.Good)
            {
                await row.Execute();
            }
        }

        void AskRotate()
        {
            IMaintenance maintenance = Backend.Maintenance;
            bool both = Backend.Installation.HasApi;
            string restarted = "U8 连接服务" + (both ? "和 API 服务" : "") + (Backend.Installation.HasEvents ? "以及事件推送服务" : "");
            string text = both ? "生成新的连接密钥，并重新启动" + restarted + "，期间调用会失败。调用方密钥保持不变。直接连接 U8 连接服务的其他程序须更新为新密钥，否则无法连接。"
                : "生成新的连接密钥，并重新启动" + restarted + "。其他计算机上的 API 服务及直接连接的其他程序，在更新为新密钥前无法连接；更换后请在「账套与访问」重新连接 Linux 主机或重新导出连接文件。";
            Shell.Open(new ConfirmDialog(Shell, "更换连接密钥", "更换并重新启动", text, delegate
            {
                Forget(Change("正在更换连接密钥并重新启动服务", delegate { return maintenance.RotateSecret(); },
                    both ? "连接密钥已更换。" : "连接密钥已更换。请在「账套与访问」重新连接 Linux 主机，或重新导出连接文件并在运行 API 服务的计算机上导入。"));
            }) { Danger = true });
        }

        void StartBackup(string file, string password)
        {
            Forget(BackupTo(file, password));
        }

        public async Task BackupTo(string file, string password)
        {
            IMaintenance maintenance = Backend.Maintenance;
            await Change("正在备份配置", delegate { maintenance.Backup(file, password); }, "备份已保存至 " + file + "。恢复时须输入备份密码，请妥善保管。");
            OfferFolder(file);
        }

        void StartRestore(RestoreRequest request)
        {
            IMaintenance maintenance = Backend.Maintenance;
            Forget(Change("正在恢复配置并重新启动服务", delegate { return maintenance.Restore(request); }, "配置已恢复，服务已重新启动。"));
        }

        public async Task ShowLogs()
        {
            IMaintenance maintenance = Backend.Maintenance;
            try
            {
                string folder = await Shell.Jobs.Run(maintenance.LogFolder);
                if (!Shell.Desktop.OpenDirectory(folder))
                {
                    Notice = new Notice(Level.Warn, "日志文件夹不存在：" + folder);
                }
            }
            catch (Exception ex)
            {
                Notice = new Notice(Level.Bad, Message(ex));
            }
        }

        // 依次执行：几项检查都要启动 U8 组件，同时执行会互相拖慢。
        public async Task CheckAll()
        {
            foreach (CheckRow row in _checks)
            {
                await row.Execute();
            }
        }

        void AskExport()
        {
            string file = Shell.Desktop.AskSave("导出诊断包", "ZIP 文件|*.zip", "u8co-diagnose-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".zip");
            if (file != null)
            {
                Forget(ExportTo(file));
            }
        }

        public async Task ExportTo(string file)
        {
            IBridgeCommands bridge = Backend.Bridge;
            await Change("正在导出诊断包", delegate { bridge.Diagnose(file); }, "诊断包已保存至 " + file + "。");
            OfferFolder(file);
        }

        void AskCompat()
        {
            string file = Shell.Desktop.AskSave("导出兼容报告", "JSON 文件|*.json", "u8co-compat-report-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".json");
            if (file != null)
            {
                Forget(ExportCompat(file));
            }
        }

        public async Task ExportCompat(string file)
        {
            Backend backend = Backend;
            await Change("正在生成兼容报告", delegate { backend.Bridge.CompatReport(file, ApiVersion(backend), ManagerVersion()); },
                "兼容报告已保存至 " + file + "。报告不会自动发送，反馈时请将该文件附于议题中。");
            if (Notice.Level == Level.Good)
            {
                Notice = new Notice(Level.Good, Notice.Text)
                {
                    ActionText = "打开文件", Action = new Command(delegate { OpenReport(file); }),
                    MoreText = "在 GitHub 反馈", More = new Command(OpenIssue)
                };
            }
        }

        void OpenReport(string file)
        {
            if (!Shell.Desktop.OpenText(file))
            {
                Notice = new Notice(Level.Warn, "无法打开文件：" + file);
            }
        }

        void OpenIssue()
        {
            if (!Shell.Desktop.OpenPage(CompatIssuePage))
            {
                Notice = new Notice(Level.Warn, "无法打开浏览器，请访问：" + CompatIssuePage);
            }
        }

        // 版本文件读不出时报告里不写 API 服务版本，不因此中止导出。
        static string ApiVersion(Backend backend)
        {
            if (!backend.Installation.HasApi)
            {
                return null;
            }
            try
            {
                return backend.Api.Version();
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        static string ManagerVersion()
        {
            object[] found = typeof(DiagnosticsViewModel).Assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
            return found.Length == 0 ? null : ((AssemblyInformationalVersionAttribute)found[0]).InformationalVersion;
        }
    }
}
