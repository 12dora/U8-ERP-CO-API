using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>概览页的一行服务。</summary>
    public sealed class ServiceRow
    {
        readonly OverviewViewModel _page;

        public ServiceRow(OverviewViewModel page, ServiceKind kind, ServiceStatus status)
        {
            _page = page;
            Kind = kind;
            Status = status;
            Start = Button("正在启动", "已启动", RunState.Stopped, delegate(IServiceControl c) { c.Start(kind); });
            Restart = new Command(delegate { _page.AskRestart(this); }, delegate { return Can(RunState.Running); });
            Stop = new Command(delegate { _page.AskStop(this); }, delegate { return Can(RunState.Running); });
        }

        public ServiceKind Kind { get; private set; }
        public ServiceStatus Status { get; private set; }
        public ICommand Start { get; private set; }
        public ICommand Restart { get; private set; }
        public ICommand Stop { get; private set; }

        public string Icon
        {
            get { return Kind == ServiceKind.Bridge ? "Link" : Kind == ServiceKind.Api ? "Globe" : "Send"; }
        }

        public string Name
        {
            get { return Texts.Service(Kind); }
        }

        public string Text
        {
            get { return Kind == ServiceKind.Bridge ? "登录 U8 并执行读写" : Kind == ServiceKind.Api ? "接收业务系统的调用" : "把 U8 单据的变化推送到接收地址"; }
        }

        public bool Stopped
        {
            get { return Status.State == RunState.Stopped; }
        }

        public bool NotStopped
        {
            get { return !Stopped; }
        }

        public Level Level
        {
            get
            {
                if (Status.State == RunState.Running)
                {
                    return Status.Healthy == false ? Level.Warn : Level.Good;
                }
                return Status.State == RunState.Stopped ? Level.Bad : Level.Neutral;
            }
        }

        public string StateText
        {
            get
            {
                switch (Status.State)
                {
                    case RunState.Running:
                        return Status.Healthy == false ? "运行异常" : "运行中";
                    case RunState.Stopped:
                        return "已停止";
                    case RunState.Changing:
                        return "正在切换";
                    default:
                        return "未安装";
                }
            }
        }

        bool Can(RunState state)
        {
            return Status.State == state && !_page.Shell.Busy;
        }

        ICommand Button(string doing, string done, RunState when, Action<IServiceControl> work)
        {
            return new Command(delegate { _page.Control(this, doing, done, work); }, delegate { return Can(when); });
        }
    }

    public sealed class OverviewViewModel : PageViewModel
    {
        const int ErrorCount = 20;

        sealed class Snapshot
        {
            public List<ServiceRow> Rows = new List<ServiceRow>();
            public List<ErrorEntry> Errors = new List<ErrorEntry>();
            public string ErrorsFailed;
            public string StartError;
            public string BridgeAddress;
            public string ApiAddress;
            public string Version;
            public PolicyView Policy;
        }

        Snapshot _data = new Snapshot();

        public OverviewViewModel(ShellViewModel shell)
            : base(shell, "概览", "Home")
        {
            Connections = new ConnectionsViewModel(shell);
            Guide = new Command(delegate { Shell.Open(new GuideDialog(Shell)); }, delegate { return Backend != null && !Shell.Busy; });
            CopyAddress = Command.With(delegate(object text)
            {
                Notice = Shell.Desktop.Copy(text as string)
                    ? new Notice(Level.Good, "地址已复制。") : new Notice(Level.Warn, "没有复制成功，请重试。");
            });
        }

        public ICommand CopyAddress { get; private set; }

        /// <summary>打开「开始使用」。</summary>
        public ICommand Guide { get; private set; }

        public ConnectionsViewModel Connections { get; private set; }

        public List<ServiceRow> Services
        {
            get { return _data.Rows; }
        }

        public List<ErrorEntry> Errors
        {
            get { return _data.Errors; }
        }

        public bool HasErrors
        {
            get { return _data.Errors.Count > 0; }
        }

        /// <summary>没有错误时显示的一句话。</summary>
        public string NoErrorsText
        {
            get { return _data.ErrorsFailed ?? "最近没有错误。"; }
        }

        /// <summary>有供业务系统调用的服务，显示「开始使用」和连接情况。</summary>
        public bool Callable
        {
            get { return Backend == null || Backend.Installation.Callable; }
        }

        public bool ShowErrors
        {
            get { return Backend != null && Backend.Installation.HasBridge; }
        }

        /// <summary>U8 连接服务上次启动失败的原因。</summary>
        public Notice StartError
        {
            get
            {
                return _data.StartError == null ? null : new Notice(Level.Bad, "U8 连接服务启动失败：" + _data.StartError);
            }
        }

        /// <summary>写入已暂停的提示。</summary>
        public Notice PauseNotice
        {
            get { return PauseBanner.Create(this, _data.Policy); }
        }

        public string ApiAddress
        {
            get { return _data.ApiAddress; }
        }

        public string BridgeAddress
        {
            get { return _data.BridgeAddress; }
        }

        public string Version
        {
            get { return _data.Version; }
        }

        protected override async Task Load()
        {
            if (_data.Rows.Count == 0)
            {
                Status = Loading();
            }
            Backend backend = Backend;
            // 单独读取，不耽误页面的其余内容。
            if (backend.Installation.Callable)
            {
                Forget(Connections.Refresh());
            }
            Snapshot data = await Shell.Jobs.Run(delegate { return Read(backend); });
            if (backend != Backend)
            {
                return;
            }
            _data = data;
            Status = null;
            Changed("Services", "Errors", "HasErrors", "NoErrorsText", "StartError", "PauseNotice", "Callable", "ShowErrors", "ApiAddress", "BridgeAddress", "Version");
        }

        public override bool Offered(Installation installation)
        {
            return true;
        }

        public override void Reset()
        {
            base.Reset();
            _data = new Snapshot();
            Connections.Reset();
        }

        public override void Tick()
        {
            if (Callable)
            {
                Connections.Tick();
            }
        }

        Snapshot Read(Backend backend)
        {
            Snapshot data = new Snapshot();
            if (backend.Installation.HasBridge)
            {
                data.Rows.Add(new ServiceRow(this, ServiceKind.Bridge, backend.Services.Status(ServiceKind.Bridge)));
                data.BridgeAddress = backend.Bridge.Address();
                ReadErrors(backend, data);
            }
            if (backend.Installation.HasApi)
            {
                data.Rows.Add(new ServiceRow(this, ServiceKind.Api, backend.Services.Status(ServiceKind.Api)));
                data.ApiAddress = backend.Api.Listen().Address;
            }
            if (backend.Installation.HasEvents)
            {
                data.Rows.Add(new ServiceRow(this, ServiceKind.Events, backend.Services.Status(ServiceKind.Events)));
            }
            foreach (ServiceRow row in data.Rows)
            {
                // 各服务分开更新，事件推送服务的版本只在没有其他服务时显示。
                data.Version = row.Kind == ServiceKind.Events ? data.Version ?? row.Status.Version : row.Status.Version ?? data.Version;
            }
            if (backend.Installation.Callable)
            {
                ReadPolicy(backend, data);
            }
            return data;
        }

        // 写入规则读不出来时，原因在写入控制页显示。
        static void ReadPolicy(Backend backend, Snapshot data)
        {
            try
            {
                data.Policy = backend.Policy.Show();
            }
            catch (ToolException)
            {
                data.Policy = null;
            }
        }

        // 错误清单读不出来时，其余内容照常显示。
        static void ReadErrors(Backend backend, Snapshot data)
        {
            try
            {
                ErrorReport report = backend.Bridge.Errors(ErrorCount);
                data.Errors = report.Items;
                data.StartError = report.StartError;
            }
            catch (Exception ex)
            {
                data.ErrorsFailed = "没有读取到错误记录：" + ex.Message;
            }
        }

        public void Control(ServiceRow row, string doing, string done, Action<IServiceControl> work)
        {
            IServiceControl services = Backend.Services;
            Forget(Change(doing + " " + row.Name, delegate { work(services); }, row.Name + done + "。"));
        }

        public void AskStop(ServiceRow row)
        {
            Shell.Open(new ConfirmDialog(Shell, "停止 " + row.Name, "停止服务", Effect(row.Kind) + "服务保持停止，直到再次启动服务或重新启动计算机。",
                delegate { Control(row, "正在停止", "已停止", delegate(IServiceControl c) { c.Stop(row.Kind); }); }) { Danger = true });
        }

        public void AskRestart(ServiceRow row)
        {
            Shell.Open(new ConfirmDialog(Shell, "重新启动 " + row.Name, "重新启动", row.Kind == ServiceKind.Events ? EventTexts.RestartEffect : Texts.RestartEffect,
                delegate { Control(row, "正在重新启动", "已重新启动", delegate(IServiceControl c) { c.Restart(row.Kind); }); }));
        }

        static string Effect(ServiceKind kind)
        {
            if (kind == ServiceKind.Events)
            {
                return "停止后不再推送事件；再次启动后，从停止的位置接着读取和推送。";
            }
            return kind == ServiceKind.Bridge ? "停止后，业务系统不能再通过接口读写 U8；U8 客户端不受影响。" : "停止后，所有业务系统的调用都会失败。";
        }
    }
}
