using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>可以勾选的一项。</summary>
    public sealed class Option : Observable
    {
        readonly Action _changed;
        bool _on;

        public Option(string text, string value, bool on, Action changed)
        {
            Text = text;
            Value = value;
            _on = on;
            _changed = changed;
        }

        public string Text { get; private set; }
        public string Value { get; private set; }

        /// <summary>鼠标停留时的完整说明；没有为 null。</summary>
        public string Hint { get; set; }

        public bool On
        {
            get { return _on; }
            set
            {
                if (Set(ref _on, value, "On") && _changed != null)
                {
                    _changed();
                }
            }
        }
    }

    /// <summary>暂停写入：全部或指定的账套，附原因。</summary>
    public sealed class PauseDialog : DialogViewModel
    {
        readonly Action<IList<string>, string> _done;
        bool _some;

        public PauseDialog(ShellViewModel shell, PolicyView view, Action<IList<string>, string> done)
            : base(shell, "暂停写入", "暂停写入")
        {
            Danger = true;
            _done = done;
            Reason = view.FreezeReason;
            Accounts = view.Accounts.ConvertAll(delegate(PolicyAccount x) { return new Option(x.Account, x.Account, x.Frozen, null); });
            Effect = "暂停后，业务系统的新增、修改、审核等写入会被拒绝，查询和 U8 客户端不受影响。"
                + (view.State == PolicyState.Off ? "首次使用时接口服务会重新启动一次。" : "");
        }

        public string Effect { get; private set; }
        public List<Option> Accounts { get; private set; }
        public string Reason { get; set; }

        public bool Some
        {
            get { return _some; }
            set
            {
                Set(ref _some, value, "Some");
                Changed("All");
            }
        }

        public bool All
        {
            get { return !_some; }
            set { Some = !value; }
        }

        protected override Task Accept()
        {
            List<string> chosen = null;
            if (Some)
            {
                chosen = Accounts.FindAll(delegate(Option x) { return x.On; }).ConvertAll(delegate(Option x) { return x.Value; });
                if (chosen.Count == 0)
                {
                    throw new ToolException("请选择要暂停的账套。");
                }
            }
            Shell.CloseDialog();
            _done(chosen, (Reason ?? "").Trim());
            return Task.FromResult(true);
        }
    }

    public sealed class WindowRow
    {
        public WindowRow(PolicyWindow window, Action<WindowRow> remove)
        {
            Days = new List<Option>();
            bool[] on = PolicyTexts.ReadDays(window.Days);
            for (int i = 0; i < on.Length; i++)
            {
                Days.Add(new Option("一二三四五六日".Substring(i, 1), null, on[i], null));
            }
            Start = window.Start;
            End = window.End;
            Remove = new Command(delegate { remove(this); });
        }

        public List<Option> Days { get; private set; }
        public string Start { get; set; }
        public string End { get; set; }
        public ICommand Remove { get; private set; }

        public PolicyWindow Read()
        {
            string days = PolicyTexts.WriteDays(Days.ConvertAll(delegate(Option x) { return x.On; }).ToArray());
            PolicyWindow window = new PolicyWindow { Days = days, Start = PolicyTexts.ReadTime(Start), End = PolicyTexts.ReadTime(End) };
            if (days.Length == 0)
            {
                throw new ToolException("每个时段至少选择一天。");
            }
            if (string.CompareOrdinal(window.Start, window.End) >= 0)
            {
                throw new ToolException("结束时间要晚于开始时间。跨夜的时段请分成两段。");
            }
            return window;
        }
    }

    /// <summary>允许写入的时间，对全部账套有效。</summary>
    public sealed class PolicyTimesDialog : DialogViewModel
    {
        readonly PolicyView _view;
        readonly Func<string, string, Task> _review;
        bool _limited;

        public PolicyTimesDialog(ShellViewModel shell, PolicyView view, Func<string, string, Task> review)
            : base(shell, "允许写入的时间", "继续")
        {
            Width = WideWidth;
            _view = view;
            _review = review;
            _limited = view.Windows.Count > 0;
            DenyDates = string.Join(Texts.Separator, view.DenyDates);
            Rows = new ObservableCollection<WindowRow>();
            foreach (PolicyWindow window in view.Windows)
            {
                Rows.Add(new WindowRow(window, Remove));
            }
            Add = new Command(AddRow);
        }

        public ObservableCollection<WindowRow> Rows { get; private set; }
        public ICommand Add { get; private set; }
        public string DenyDates { get; set; }

        public bool Limited
        {
            get { return _limited; }
            set
            {
                Set(ref _limited, value, "Limited");
                Changed("Always");
                if (value && Rows.Count == 0)
                {
                    AddRow();
                }
            }
        }

        public bool Always
        {
            get { return !_limited; }
            set { Limited = !value; }
        }

        void AddRow()
        {
            Rows.Add(new WindowRow(new PolicyWindow { Days = "1-5", Start = "08:00", End = "18:00" }, Remove));
        }

        void Remove(WindowRow row)
        {
            Rows.Remove(row);
        }

        protected override Task Accept()
        {
            List<PolicyWindow> windows = new List<PolicyWindow>();
            foreach (WindowRow row in Limited ? (IEnumerable<WindowRow>)Rows : new WindowRow[0])
            {
                windows.Add(row.Read());
            }
            if (Limited && windows.Count == 0)
            {
                throw new ToolException("请添加至少一个时段，或选择「不限」。");
            }
            return _review("确认写入时间的改动", PolicyDocument.Times(_view.Document, windows, PolicyTexts.ReadDates(DenyDates)));
        }
    }

    /// <summary>保存之前列出改动；放宽的内容逐条勾选后才能保存。</summary>
    public sealed class PolicyReviewDialog : DialogViewModel
    {
        readonly Action<IList<string>> _save;
        readonly List<PolicyChangeGroup> _widening;
        readonly DialogViewModel _back;

        public PolicyReviewDialog(ShellViewModel shell, string title, PolicyView view, IEnumerable<PolicyChange> changes, Action<IList<string>> save)
            : base(shell, title, "保存")
        {
            Width = WideWidth;
            EnterAccepts = false;
            _save = save;
            _back = shell.Dialog;
            CancelText = _back == null ? "取消" : "返回";
            _widening = PolicyTexts.Widening(changes, view);
            Widening = _widening.ConvertAll(delegate(PolicyChangeGroup x) { return new Option(x.Text, null, false, Counted); });
            Narrowing = PolicyTexts.Narrowing(changes);
        }

        public List<Option> Widening { get; private set; }
        public string[] Narrowing { get; private set; }

        public bool HasWidening
        {
            get { return Widening.Count > 0; }
        }

        public bool HasNarrowing
        {
            get { return Narrowing.Length > 0; }
        }

        int Confirmed
        {
            get { return Widening.FindAll(delegate(Option x) { return x.On; }).Count; }
        }

        public string CountText
        {
            get { return "已确认 " + Confirmed + " / " + Widening.Count; }
        }

        // 从编辑对话框来时回到那里，填写的内容还在。
        protected override void Cancel()
        {
            if (_back == null)
            {
                Shell.CloseDialog();
                return;
            }
            Shell.Open(_back);
        }

        protected override bool CanAccept
        {
            get { return Confirmed == Widening.Count; }
        }

        void Counted()
        {
            Changed("CountText");
            CommandManager.InvalidateRequerySuggested();
        }

        protected override Task Accept()
        {
            List<string> ids = new List<string>();
            foreach (PolicyChangeGroup group in _widening)
            {
                ids.AddRange(group.Ids);
            }
            Shell.CloseDialog();
            _save(ids);
            return Task.FromResult(true);
        }
    }
}
