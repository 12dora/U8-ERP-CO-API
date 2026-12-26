using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>放行表里的一格：允许、不允许，或包含的几项只允许了一部分（null）。</summary>
    public sealed class GrantCell : Observable
    {
        readonly Action<bool> _set;
        bool? _on;

        public GrantCell(string name, bool exists, Action<bool> set)
        {
            Name = name;
            Exists = exists;
            _set = set;
        }

        public string Name { get; private set; }

        /// <summary>这种单据没有这项操作时为假，格子留空。</summary>
        public bool Exists { get; private set; }

        public bool? On
        {
            get { return _on; }
            set { _set(value == true); }
        }

        public void Show(bool? value)
        {
            _on = value;
            Changed("On");
        }
    }

    /// <summary>放行表的一行：一种单据。</summary>
    public sealed class GrantRow : Observable
    {
        readonly Dictionary<string, Option> _ops = new Dictionary<string, Option>();
        readonly Action _changed;
        bool _open;
        bool _silent;

        public GrantRow(PolicyType type, PolicyView view, ICollection<Grant> granted, Action changed)
        {
            Type = type;
            _changed = changed;
            Rest = new List<Option>();
            foreach (string op in type.Ops)
            {
                Named label = view.Ops.Find(delegate(Named x) { return x.Code == op; });
                string text = label == null ? op : label.Label;
                // 名称后面括号里的举例只在鼠标停留时显示。
                Option option = new Option(text.Split('（')[0], op, PolicyGrants.Allows(granted, type.Code, op), Update) { Hint = text };
                _ops[op] = option;
                if (!PolicyCatalog.IsColumn(op))
                {
                    Rest.Add(option);
                }
            }
            All = Cell(type.Label, type.Ops);
            Cells = new List<GrantCell>();
            foreach (string op in PolicyCatalog.Columns)
            {
                Cells.Add(Cell(type.Label + " " + op, _ops.ContainsKey(op) ? new string[] { op } : new string[0]));
            }
            RestCell = Cell(type.Label + " 其他", Rest.ConvertAll(delegate(Option x) { return x.Value; }).ToArray());
            Toggle = new Command(delegate { Open = !Open; });
            Refresh();
        }

        public PolicyType Type { get; private set; }

        /// <summary>行首的勾选框，代表这种单据的全部操作。</summary>
        public GrantCell All { get; private set; }

        public List<GrantCell> Cells { get; private set; }

        /// <summary>「其他」列，展开后逐项选择。</summary>
        public GrantCell RestCell { get; private set; }

        public List<Option> Rest { get; private set; }
        public ICommand Toggle { get; private set; }

        public bool Open
        {
            get { return _open; }
            set { Set(ref _open, value, "Open"); }
        }

        public bool Any
        {
            get { return On(Type.Ops) != false; }
        }

        GrantCell Cell(string name, string[] ops)
        {
            return new GrantCell(name, ops.Length > 0, delegate(bool on) { Put(ops, on); });
        }

        public void Put(string[] ops, bool on)
        {
            _silent = true;
            foreach (string op in ops)
            {
                _ops[op].On = on;
            }
            _silent = false;
            Update();
        }

        bool? On(string[] ops)
        {
            int count = Array.FindAll(ops, delegate(string x) { return _ops[x].On; }).Length;
            return count == 0 ? false : count == ops.Length ? true : (bool?)null;
        }

        void Update()
        {
            if (!_silent)
            {
                Refresh();
                _changed();
            }
        }

        void Refresh()
        {
            All.Show(On(Type.Ops));
            for (int i = 0; i < Cells.Count; i++)
            {
                Cells[i].Show(Cells[i].Exists && _ops[PolicyCatalog.Columns[i]].On);
            }
            RestCell.Show(RestCell.Exists ? On(Rest.ConvertAll(delegate(Option x) { return x.Value; }).ToArray()) : false);
        }

        public void Collect(ICollection<Grant> chosen)
        {
            foreach (KeyValuePair<string, Option> op in _ops)
            {
                if (op.Value.On)
                {
                    chosen.Add(new Grant(Type.Code, op.Key));
                }
            }
        }
    }

    public sealed class GrantGroup : Observable
    {
        public GrantGroup(string name, List<GrantRow> rows)
        {
            Name = name;
            Rows = rows;
        }

        public string Name { get; private set; }
        public List<GrantRow> Rows { get; private set; }

        /// <summary>有放行内容的单据数和总数。</summary>
        public string Count
        {
            get { return Rows.FindAll(delegate(GrantRow x) { return x.Any; }).Count + "/" + Rows.Count; }
        }

        public void Update()
        {
            Changed("Count");
        }
    }

    /// <summary>一个账套允许的单据、操作和上限。</summary>
    public sealed class PolicyDialog : DialogViewModel
    {
        const int Everything = 0;
        const int Chosen = 1;
        const int Nothing = 2;
        const double TableWidth = 832;

        readonly PolicyView _view;
        readonly PolicyAccount _account;
        readonly string _label;
        readonly HashSet<Grant> _granted;
        readonly Func<string, string, Task> _review;
        GrantGroup _group;
        string _search = "";
        int _mode;
        int _tab;

        public PolicyDialog(ShellViewModel shell, PolicyView view, PolicyAccount account, Func<string, string, Task> review)
            : base(shell, "账套 " + shell.Backend.AccountNames.Label(account.Account) + " 的写入规则", "继续")
        {
            Width = TableWidth;
            Fill = true;
            EnterAccepts = false;
            _view = view;
            _account = account;
            _label = shell.Backend.AccountNames.Label(account.Account);
            _review = review;
            _granted = new HashSet<Grant>(account.Allow);
            _mode = PolicyGrants.Everything(_granted) ? Everything : _granted.Count == 0 ? Nothing : Chosen;
            Groups = PolicyCatalog.Build(view, _granted).ConvertAll<GrantGroup>(Group);
            _group = Groups[0];
            PerDay = PolicyTexts.Limit(account.Limits.PerDay);
            PerMinute = PolicyTexts.Limit(account.Limits.PerMinute);
            Amount = PolicyTexts.Limit(account.Limits.Amount);
            Lines = PolicyTexts.Limit(account.Limits.Lines);
            AllowOperators = string.Join(Texts.Separator, account.AllowOperators);
            DenyOperators = string.Join(Texts.Separator, account.DenyOperators);
            Clear = new Command(delegate { PutShown(false); });
            ClearSearch = new Command(delegate { Search = ""; });
        }

        public List<GrantGroup> Groups { get; private set; }
        public ICommand Clear { get; private set; }
        public ICommand ClearSearch { get; private set; }
        public string PerDay { get; set; }
        public string PerMinute { get; set; }
        public string Amount { get; set; }
        public string Lines { get; set; }
        public string AllowOperators { get; set; }
        public string DenyOperators { get; set; }
        public bool More { get; set; }

        /// <summary>0 单据和操作，1 上限和操作员。</summary>
        public int Tab
        {
            get { return _tab; }
            set
            {
                _tab = value;
                Changed("ShowOps", "ShowLimits");
            }
        }

        public bool ShowOps
        {
            get { return _tab == 0; }
            set { Tab = value ? 0 : 1; }
        }

        public bool ShowLimits
        {
            get { return _tab == 1; }
            set { Tab = value ? 1 : 0; }
        }

        /// <summary>下拉框的序号：全部写入、只允许勾选的、不允许写入（只读）。</summary>
        public int Mode
        {
            get { return _mode; }
            set
            {
                Set(ref _mode, value, "Mode");
                Changed("Choosing", "ModeText");
            }
        }

        public bool Choosing
        {
            get { return _mode == Chosen; }
        }

        public string ModeText
        {
            get
            {
                return _mode == Everything ? "允许全部单据的全部操作，后续新增的单据和操作也包含在内。" : "账套 " + _label + " 不接受任何写入，查询不受影响。";
            }
        }

        public GrantGroup SelectedGroup
        {
            get { return _search.Length > 0 ? null : _group; }
            set
            {
                if (value != null)
                {
                    _group = value;
                    _search = "";
                    Changed("SelectedGroup", "Search", "Rows", "NoRows", "Searching");
                }
            }
        }

        public string Search
        {
            get { return _search; }
            set
            {
                _search = (value ?? "").Trim();
                Changed("SelectedGroup", "Search", "Rows", "NoRows", "Searching");
            }
        }

        public bool Searching
        {
            get { return _search.Length > 0; }
        }

        public List<GrantRow> Rows
        {
            get
            {
                if (!Searching)
                {
                    return _group.Rows;
                }
                List<GrantRow> found = new List<GrantRow>();
                foreach (GrantGroup group in Groups)
                {
                    found.AddRange(group.Rows.FindAll(delegate(GrantRow x) { return x.Type.Label.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0; }));
                }
                return found;
            }
        }

        public bool NoRows
        {
            get { return Rows.Count == 0; }
        }

        GrantGroup Group(PolicyGroup source)
        {
            List<GrantRow> rows = new List<GrantRow>();
            GrantGroup group = new GrantGroup(source.Name, rows);
            foreach (PolicyType type in source.Types)
            {
                rows.Add(new GrantRow(type, _view, _granted, group.Update));
            }
            return group;
        }

        void PutShown(bool on)
        {
            foreach (GrantRow row in Rows)
            {
                row.Put(row.Type.Ops, on);
            }
        }

        List<Grant> Allowed()
        {
            if (_mode != Chosen)
            {
                return _mode == Nothing ? new List<Grant>() : new List<Grant> { new Grant(Grant.Any, Grant.Any) };
            }
            HashSet<Grant> chosen = new HashSet<Grant>();
            List<PolicyType> types = new List<PolicyType>();
            foreach (GrantGroup group in Groups)
            {
                foreach (GrantRow row in group.Rows)
                {
                    types.Add(row.Type);
                    row.Collect(chosen);
                }
            }
            return PolicyGrants.Collect(_granted, types, chosen);
        }

        protected override Task Accept()
        {
            PolicyAccount after = new PolicyAccount
            {
                Account = _account.Account, AllowOperators = Texts.Split(AllowOperators), DenyOperators = Texts.Split(DenyOperators),
                Limits = new PolicyLimits
                {
                    PerDay = PolicyTexts.ReadLimit(PerDay, "每天写入次数", true), PerMinute = PolicyTexts.ReadLimit(PerMinute, "每分钟写入次数", true),
                    Lines = PolicyTexts.ReadLimit(Lines, "单张行数", true), Amount = PolicyTexts.ReadLimit(Amount, "单张金额", false)
                }
            };
            after.Allow.AddRange(Allowed());
            return _review("确认账套 " + _label + " 的改动", PolicyDocument.Account(_view.Document, _account, after));
        }
    }
}
