using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>调用记录页的一行调用方。</summary>
    public sealed class CallerRow : Observable
    {
        bool _selected;

        public CallerRow(CallerUsage caller, Action<CallerRow> select)
        {
            Caller = caller;
            Select = new Command(delegate { select(this); });
        }

        public CallerUsage Caller { get; private set; }
        public ICommand Select { get; private set; }

        public string Name
        {
            get { return Caller.Name ?? "未知调用方"; }
        }

        public bool Selected
        {
            get { return _selected; }
            set { Set(ref _selected, value, "Selected"); }
        }
    }

    /// <summary>调用记录：各调用方在一段时间内的调用情况。</summary>
    public sealed class UsageViewModel : PageViewModel
    {
        const int FailureCount = 10;
        static readonly int[] Days = new int[] { 1, 7, 30 };

        List<CallerRow> _rows;
        CallerRow _selected;
        IList<FailedCall> _failures;
        string _failuresText;
        int _period = 1;

        public UsageViewModel(ShellViewModel shell)
            : base(shell, "调用记录", "Chart")
        {
        }

        /// <summary>下拉框的序号，对应 Days。</summary>
        public int Period
        {
            get { return _period; }
            set
            {
                if (value >= 0 && Set(ref _period, value, "Period"))
                {
                    Forget(Reload());
                }
            }
        }

        /// <summary>读到内容或期间内没有调用时都可以换期间。</summary>
        public bool ShowPeriod
        {
            get { return _rows != null; }
        }

        public List<CallerRow> Rows
        {
            get { return _rows; }
        }

        public CallerRow Selected
        {
            get { return _selected; }
        }

        public string OperationsTitle
        {
            get { return _selected == null ? null : _selected.Name + "：最常用的操作"; }
        }

        public string FailuresTitle
        {
            get { return _selected == null ? null : _selected.Name + "：最近的失败"; }
        }

        public IList<FailedCall> Failures
        {
            get { return _failures; }
        }

        public bool HasFailures
        {
            get { return _failures != null && _failures.Count > 0; }
        }

        /// <summary>没有失败记录时显示的一句话。</summary>
        public string FailuresText
        {
            get { return _failuresText; }
        }

        public override void Reset()
        {
            base.Reset();
            _rows = null;
            _selected = null;
        }

        protected override async Task Load()
        {
            Backend backend = Backend;
            if (!backend.Installation.HasApi)
            {
                Show(null, new PageStatus("Chart", "本机未安装 API 服务", "调用记录须在安装了 API 服务的计算机上查看。"));
                return;
            }
            if (_rows == null)
            {
                Show(null, Loading());
            }
            int days = Days[_period];
            IList<CallerUsage> callers;
            try
            {
                callers = await Shell.Jobs.Run(delegate { return backend.Usage.Callers(days); });
            }
            catch (ToolException ex)
            {
                if (ex.Code != UsageJson.NotConfigured)
                {
                    throw;
                }
                callers = null;
            }
            if (backend != Backend || days != Days[_period])
            {
                return;
            }
            Show(callers);
        }

        void Show(IList<CallerUsage> callers)
        {
            if (callers == null)
            {
                Show(null, new PageStatus("Chart", "未启用调用记录", "启用后记录各调用方的调用次数和失败原因。API 服务将重新启动一次，期间调用会失败。")
                {
                    ActionText = "启用并重新启动", Primary = true, Action = new Command(Enable, delegate { return !Shell.Busy; })
                });
                return;
            }
            List<CallerRow> rows = new List<CallerRow>();
            foreach (CallerUsage caller in callers)
            {
                rows.Add(new CallerRow(caller, Select));
            }
            string before = _selected == null ? null : _selected.Name;
            Show(rows, rows.Count > 0 ? null : new PageStatus("Chart", "所选时段内暂无调用记录", null));
            if (rows.Count > 0)
            {
                Select(rows.Find(delegate(CallerRow x) { return x.Name == before; }) ?? rows[0]);
            }
        }

        void Show(List<CallerRow> rows, PageStatus status)
        {
            _rows = rows;
            Status = status;
            Changed("Rows", "ShowPeriod");
        }

        public void Select(CallerRow row)
        {
            foreach (CallerRow other in _rows)
            {
                other.Selected = other == row;
            }
            _selected = row;
            Forget(ReadFailures(row));
        }

        async Task ReadFailures(CallerRow row)
        {
            IUsageCommands usage = Backend.Usage;
            int days = Days[_period];
            bool ask = row.Caller.HasFailures;
            ShowFailures(null, ask ? "正在读取" : "所选时段内无失败调用。");
            if (!ask)
            {
                return;
            }
            IList<FailedCall> found = null;
            string text = "未找到失败明细。";
            try
            {
                found = await Shell.Jobs.Run(delegate { return usage.Failures(row.Caller.Name, days, FailureCount); });
            }
            catch (Exception ex)
            {
                text = Message(ex);
            }
            if (_selected == row)
            {
                ShowFailures(found, text);
            }
        }

        void ShowFailures(IList<FailedCall> failures, string text)
        {
            _failures = failures;
            _failuresText = text;
            Changed("Selected", "OperationsTitle", "FailuresTitle", "Failures", "HasFailures", "FailuresText");
        }

        void Enable()
        {
            IUsageCommands usage = Backend.Usage;
            Forget(Change("正在启用调用记录并重新启动 API 服务", delegate { usage.Enable(); }, "调用记录已启用，将开始记录后续调用。"));
        }
    }
}
