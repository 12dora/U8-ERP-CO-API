using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    public enum LinuxPairState
    {
        Idle,
        Preparing,
        Waiting,
        Verifying,
        Testing,
        Connected,
        Failed
    }

    /// <summary>连接 Linux 主机：生成配对安装命令、跟踪配对与连接测试，关闭窗口即停止配对。</summary>
    public sealed class LinuxConnectDialog : DialogViewModel
    {
        const int PollIntervalSeconds = 3;
        const int VerifyTimeoutSeconds = 180;

        readonly Backend _backend;
        readonly Action<string> _onAllowed;
        LinuxPairState _state;
        Level _stateLevel;
        string _address;
        string _client;
        string _command;
        string _copyText = "复制命令";
        string _reason;
        string _detail;
        int _remaining;
        int _verifyElapsed;
        int _pollWait;
        bool _verifyPolling;
        DateTime? _pairedAt;
        ConnectionRow _lastPeer;
        int _runId;
        CancellationTokenSource _cancel;

        public LinuxConnectDialog(ShellViewModel shell, Backend backend, string initialAddress, Action<string> onAllowed)
            : base(shell, "连接 Linux 主机", "生成安装命令")
        {
            Width = WideWidth;
            CancelText = "关闭";
            _backend = backend;
            _onAllowed = onAllowed;
            _address = (initialAddress ?? "").Trim();
            Checks = new ObservableCollection<CheckItem>();
            Copy = new Command(CopyCommand, delegate { return HasCommand; });
            Test = new Command(delegate { PageViewModel.Forget(RunTest()); }, CanTest);
        }

        public string Intro
        {
            get { return "生成安装命令时将允许该主机访问。新增地址将重新启动 U8 连接服务。"; }
        }

        public ObservableCollection<CheckItem> Checks { get; private set; }
        public ICommand Copy { get; private set; }
        public ICommand Test { get; private set; }

        public string Address
        {
            get { return _address; }
            set
            {
                if (!Set(ref _address, value, "Address"))
                {
                    return;
                }
                if (_state != LinuxPairState.Idle)
                {
                    Stop();
                    _client = null;
                    Clear(LinuxPairState.Idle);
                }
                Error = null;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public bool CanEditAddress
        {
            get { return _state != LinuxPairState.Preparing && _state != LinuxPairState.Testing; }
        }

        public LinuxPairState State
        {
            get { return _state; }
        }

        public bool HasState
        {
            get { return _state != LinuxPairState.Idle; }
        }

        public Level StateLevel
        {
            get { return _stateLevel; }
        }

        public string StateText
        {
            get
            {
                switch (_state)
                {
                    case LinuxPairState.Preparing:
                        return "正在检查并生成安装命令";
                    case LinuxPairState.Waiting:
                        return "等待执行";
                    case LinuxPairState.Verifying:
                        return "已配对，正在测试连接";
                    case LinuxPairState.Testing:
                        return "正在测试连接";
                    case LinuxPairState.Connected:
                        return "连接正常";
                    case LinuxPairState.Failed:
                        return _reason ?? "连接失败";
                    default:
                        return null;
                }
            }
        }

        public string StateDetail
        {
            get { return _detail; }
        }

        public bool ShowRemaining
        {
            get { return _state == LinuxPairState.Waiting; }
        }

        public string RemainingText
        {
            get { return "剩余 " + Texts.Elapsed(_remaining); }
        }

        public string InstallCommand
        {
            get { return _command; }
        }

        public bool HasCommand
        {
            get { return !string.IsNullOrEmpty(_command); }
        }

        public string CopyText
        {
            get { return _copyText; }
            private set { Set(ref _copyText, value, "CopyText"); }
        }

        public bool HasChecks
        {
            get { return Checks.Count > 0; }
        }

        bool CanStart
        {
            get { return _state == LinuxPairState.Idle || _state == LinuxPairState.Connected || _state == LinuxPairState.Failed; }
        }

        protected override bool CanAccept
        {
            get { return CanStart; }
        }

        protected override bool CanCancel
        {
            get { return true; }
        }

        public override void Tick()
        {
            if (_state == LinuxPairState.Waiting)
            {
                if (_remaining > 0)
                {
                    _remaining--;
                    Changed("RemainingText");
                }
                return;
            }
            if (_state == LinuxPairState.Verifying)
            {
                TickVerify();
            }
        }

        public override void Closed()
        {
            Stop();
        }

        protected override Task Accept()
        {
            string client = PairJson.ClientAddress(_address);
            PageViewModel.Forget(RunPair(client));
            return Task.FromResult(true);
        }

        bool CanTest()
        {
            return !string.IsNullOrWhiteSpace(_address) && CanStart;
        }

        void CopyCommand()
        {
            if (HasCommand)
            {
                CopyText = Shell.Desktop.Copy(_command) ? "已复制" : "重试";
            }
        }

        void Clear(LinuxPairState nextState)
        {
            Checks.Clear();
            _command = null;
            _copyText = "复制命令";
            _remaining = 0;
            _pairedAt = null;
            _lastPeer = null;
            SetState(nextState, Level.Neutral, null, null);
        }

        int Begin(LinuxPairState nextState, string client)
        {
            Stop();
            _client = client;
            _cancel = new CancellationTokenSource();
            Error = null;
            Clear(nextState);
            return _runId;
        }

        void Stop()
        {
            _runId++;
            _verifyPolling = false;
            CancellationTokenSource current = _cancel;
            _cancel = null;
            if (current != null)
            {
                current.Cancel();
            }
        }

        async Task RunPair(string client)
        {
            int runId = Begin(LinuxPairState.Preparing, client);
            if (!await ExecuteScript(runId, client, false))
            {
                return;
            }
            EnterVerifying(runId, client);
        }

        async Task RunTest()
        {
            if (!CanTest())
            {
                return;
            }
            Error = null;
            string client;
            try
            {
                client = PairJson.ClientAddress(_address);
            }
            catch (ToolException ex)
            {
                Error = ex.Message;
                return;
            }
            int runId = Begin(LinuxPairState.Testing, client);
            if (!await ExecuteScript(runId, client, true))
            {
                return;
            }
            CheckItem failed = FindBadCheck();
            if (failed != null)
            {
                SetState(LinuxPairState.Failed, Level.Bad, "检查未通过", failed.Text);
                return;
            }
            await CheckPeer(runId, client, false);
        }

        async Task<bool> ExecuteScript(int runId, string client, bool testOnly)
        {
            CancellationToken token = _cancel.Token;
            SynchronizationContext ui = SynchronizationContext.Current;
            int uiThread = Thread.CurrentThread.ManagedThreadId;
            IBridgeCommands bridge = _backend.Bridge;
            try
            {
                await Shell.Jobs.Run<object>(delegate
                {
                    bridge.PairConnection(client, testOnly, delegate(PairEvent ev)
                    {
                        Post(ui, uiThread, delegate { HandleEvent(runId, ev); });
                    }, token);
                    return null;
                });
                return runId == _runId;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                if (runId == _runId)
                {
                    FailFromException(ex);
                }
                return false;
            }
        }

        void HandleEvent(int runId, PairEvent ev)
        {
            if (runId != _runId || ev == null)
            {
                return;
            }
            if (ev.Kind == PairEventKind.Check && ev.Check != null)
            {
                Checks.Add(ev.Check);
                Changed("HasChecks");
                return;
            }
            if (ev.Kind == PairEventKind.Waiting)
            {
                _command = ev.Command;
                _remaining = ev.ExpiresIn;
                _copyText = "复制命令";
                SetState(LinuxPairState.Waiting, Level.Neutral, null, "在目标 Linux 主机上运行以下命令。单次有效，关闭本窗口将停止配对。");
                if (_onAllowed != null)
                {
                    _onAllowed(string.IsNullOrEmpty(ev.Client) ? _client : ev.Client);
                }
            }
        }

        void EnterVerifying(int runId, string client)
        {
            _command = null;
            _verifyElapsed = 0;
            _pollWait = 0;
            _pairedAt = null;
            _lastPeer = null;
            SetState(LinuxPairState.Verifying, Level.Neutral, null, "目标 Linux 主机已获取连接信息，正在等待 API 服务连接本机。");
            PageViewModel.Forget(CheckPeer(runId, client, true));
        }

        void TickVerify()
        {
            _verifyElapsed++;
            _pollWait++;
            if (_verifyPolling)
            {
                return;
            }
            if (_verifyElapsed >= VerifyTimeoutSeconds)
            {
                if (_lastPeer != null)
                {
                    SetState(LinuxPairState.Failed, _lastPeer.Level, _lastPeer.StateText, _lastPeer.Text);
                }
                else
                {
                    SetState(LinuxPairState.Failed, Level.Warn, "尚未收到连接", "目标 Linux 主机已完成配对，但尚未连接 U8 连接服务。请查看 Linux 主机上的安装输出，或稍后单击「测试连接」。");
                }
                return;
            }
            if (_pollWait >= PollIntervalSeconds)
            {
                _pollWait = 0;
                PageViewModel.Forget(CheckPeer(_runId, _client, true));
            }
        }

        async Task CheckPeer(int runId, string client, bool verifying)
        {
            _verifyPolling = verifying;
            IBridgeCommands bridge = _backend.Bridge;
            PeerReport report;
            try
            {
                report = await Shell.Jobs.Run(delegate { return bridge.Peers(); });
            }
            catch (Exception ex)
            {
                if (runId == _runId)
                {
                    _verifyPolling = false;
                    SetState(LinuxPairState.Failed, Level.Bad, "连接检查失败", PageViewModel.Message(ex));
                }
                return;
            }
            if (runId != _runId)
            {
                return;
            }
            _verifyPolling = false;
            if (verifying && _pairedAt == null && report != null)
            {
                _pairedAt = report.Now;
            }
            ApplyPeer(Connections.ForClient(report, client, verifying ? _pairedAt : (DateTime?)null), verifying);
        }

        void ApplyPeer(ConnectionRow row, bool verifying)
        {
            if (row != null && row.Level == Level.Good)
            {
                SetState(LinuxPairState.Connected, Level.Good, null, row.Text);
                return;
            }
            // 重新配对时，原服务在更新设置前仍使用旧密钥访问；等待期内只记录，到时仍未正常才报告。
            if (verifying)
            {
                _lastPeer = row;
                return;
            }
            if (row != null)
            {
                SetState(LinuxPairState.Failed, row.Level, row.StateText, row.Text);
                return;
            }
            SetState(LinuxPairState.Failed, Level.Warn, "未连接过", "该计算机尚未连接 U8 连接服务。请单击「生成安装命令」进行配对。");
        }

        void FailFromException(Exception ex)
        {
            ToolException tool = ex as ToolException;
            _command = null;
            if (tool != null && tool.Code == "expired")
            {
                SetState(LinuxPairState.Failed, Level.Warn, "配对码已过期", "配对码有效时间为 10 分钟，请重新单击「生成安装命令」。");
                return;
            }
            CheckItem failed = FindBadCheck();
            SetState(LinuxPairState.Failed, Level.Bad, failed != null ? "检查未通过" : "操作未完成", PageViewModel.Message(ex));
        }

        CheckItem FindBadCheck()
        {
            foreach (CheckItem item in Checks)
            {
                if (item.Level == Level.Bad)
                {
                    return item;
                }
            }
            return null;
        }

        void SetState(LinuxPairState state, Level level, string reason, string detail)
        {
            _state = state;
            _stateLevel = level;
            _reason = reason;
            _detail = detail;
            NotifyState();
        }

        void NotifyState()
        {
            Changed("State", "HasState", "StateLevel", "StateText", "StateDetail", "ShowRemaining", "RemainingText",
                "InstallCommand", "HasCommand", "CopyText", "CanEditAddress", "HasChecks");
            CommandManager.InvalidateRequerySuggested();
        }

        static void Post(SynchronizationContext ui, int uiThread, Action action)
        {
            if (ui != null && Thread.CurrentThread.ManagedThreadId != uiThread)
            {
                ui.Post(delegate { action(); }, null);
            }
            else
            {
                action();
            }
        }
    }
}
