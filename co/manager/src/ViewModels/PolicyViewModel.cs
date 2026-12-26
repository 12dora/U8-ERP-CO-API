using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>写入控制页的一行账套。</summary>
    public sealed class PolicyRow
    {
        readonly PolicyAccount _account;
        readonly bool _windowOpen;

        public PolicyRow(PolicyViewModel page, PolicyView view, PolicyAccount account, AccountNames names)
        {
            _account = account;
            AccountName = names.Name(account.Account);
            _windowOpen = view.WindowOpen;
            Allowed = PolicyGrants.Summary(view, account);
            Edit = new Command(delegate { page.AskEdit(account); }, delegate { return !page.Shell.Busy && !view.ReadOnly; });
        }

        /// <summary>未知时为 null。</summary>
        public string AccountName { get; private set; }
        public string Allowed { get; private set; }
        public ICommand Edit { get; private set; }

        public string Account
        {
            get { return _account.Account; }
        }

        public string Limits
        {
            get { return "上限：" + PolicyTexts.Limits(_account.Limits); }
        }

        public string Used
        {
            get { return _account.UsedToday == null ? "" : _account.UsedToday + " 次"; }
        }

        bool Closed
        {
            get { return _account.Allow.Count == 0 || (_account.ReadOnly && !_account.ReadOnlyExceptions); }
        }

        public string StateText
        {
            get
            {
                if (_account.ReadOnly)
                {
                    return _account.ReadOnlyExceptions ? "只读，有例外" : "只读";
                }
                return _account.Allow.Count == 0 ? "不可写入" : _account.Frozen ? "已暂停" : _windowOpen ? "可写入" : "不在时段内";
            }
        }

        public Level Level
        {
            get { return Closed ? Level.Neutral : _account.Frozen || !_windowOpen ? Level.Warn : Level.Good; }
        }
    }

    /// <summary>写入控制：暂停和恢复写入，每个账套允许的单据、操作和上限。</summary>
    public sealed class PolicyViewModel : PageViewModel
    {
        PolicyView _view;
        List<PolicyRow> _rows;

        public PolicyViewModel(ShellViewModel shell)
            : base(shell, "写入控制", "Lock")
        {
            Func<bool> idle = delegate { return !Shell.Busy; };
            Func<bool> editable = delegate { return !Shell.Busy && (_view == null || !_view.ReadOnly); };
            Pause = new Command(delegate { Shell.Open(new PauseDialog(Shell, _view, StartPause)); }, idle);
            Undo = new Command(delegate { Forget(AskUndo()); }, idle);
            EditTimes = new Command(delegate { Shell.Open(new PolicyTimesDialog(Shell, _view, Reviewer())); }, editable);
            SwitchUnlisted = new Command(delegate { Forget(AskUnlisted()); }, editable);
        }

        public ICommand Pause { get; private set; }
        public ICommand Undo { get; private set; }
        public ICommand EditTimes { get; private set; }
        public ICommand SwitchUnlisted { get; private set; }

        public List<PolicyRow> Rows
        {
            get { return _rows; }
        }

        public bool NoRows
        {
            get { return _rows != null && _rows.Count == 0; }
        }

        /// <summary>规则失效时所有写入本来就被拒绝，不提供暂停。</summary>
        public bool CanPause
        {
            get { return _view != null && _view.State != PolicyState.Invalid && !_view.FrozenAll; }
        }

        public bool CanUndo
        {
            get { return Ready && _view != null && _view.HasPrevious; }
        }

        public Notice Banner
        {
            get { return PauseBanner.Create(this, _view); }
        }

        /// <summary>规则文件不能由本工具原样改写时的说明，没有为 null。</summary>
        public Notice ReadOnlyNote
        {
            get
            {
                return _view == null || !_view.ReadOnly ? null
                    : new Notice(Level.Warn, "规则文件中有位数过多的数字，本页仅可查看；修改规则文件后，使用 set-policy.ps1 -Policy <文件> 保存。");
            }
        }

        public string TimesText
        {
            get { return _view == null ? null : PolicyTexts.Times(_view); }
        }

        public string UnlistedText
        {
            get { return _view != null && _view.UnlistedAllow ? "允许全部写入" : "不允许写入"; }
        }

        public string UnlistedAction
        {
            get { return _view != null && _view.UnlistedAllow ? "改为不允许" : "改为允许"; }
        }

        public override void Reset()
        {
            base.Reset();
            _view = null;
            _rows = null;
        }

        protected override async Task Load()
        {
            if (_view == null)
            {
                Status = Loading();
            }
            Backend backend = Backend;
            PolicyView view;
            try
            {
                view = await Shell.Jobs.Run(delegate { return backend.Policy.Show(); });
            }
            catch (Exception)
            {
                // 读不出来时不能再按旧内容暂停或撤销。
                _view = backend == Backend ? null : _view;
                Shown();
                throw;
            }
            if (backend != Backend)
            {
                return;
            }
            _view = view;
            Status = Empty(view);
            ShowRows();
            Forget(LoadNames(ShowRows));
        }

        void ShowRows()
        {
            PolicyView view = _view;
            if (view != null)
            {
                _rows = view.Accounts.ConvertAll(delegate(PolicyAccount x) { return new PolicyRow(this, view, x, Backend.AccountNames); });
            }
            Shown();
        }

        void Shown()
        {
            Changed("Rows", "NoRows", "CanPause", "CanUndo", "Banner", "ReadOnlyNote", "TimesText", "UnlistedText", "UnlistedAction");
        }

        PageStatus Empty(PolicyView view)
        {
            Func<bool> idle = delegate { return !Shell.Busy; };
            if (view.State == PolicyState.Off)
            {
                return new PageStatus("Lock", "未启用写入规则", "当前写入仅受账套的只读设置限制。启用后，可按账套指定允许的单据、操作和上限。")
                {
                    ActionText = "启用写入规则", Primary = true, Action = new Command(AskEnable, idle)
                };
            }
            if (view.State == PolicyState.Invalid)
            {
                return new PageStatus("Error", "写入规则无效，已拒绝全部写入", view.Error)
                {
                    ActionText = view.HasPrevious ? "撤销上次修改" : "重新建立规则",
                    Action = view.HasPrevious ? Undo : new Command(delegate { Forget(Try(delegate { return Review(view, "重新建立写入规则", PolicyDocument.Open); })); }, idle)
                };
            }
            return null;
        }

        void AskEnable()
        {
            Shell.Open(new ConfirmDialog(Shell, "启用写入规则", "启用并重新启动", "启用时保持现状：当前可写入的账套仍可写入全部单据，后续可逐个账套调整。"
                + "接口服务将重新启动一次，期间调用会失败；后续修改规则无需重新启动。", delegate { Forget(Try(Enable)); }));
        }

        // 目录里留有以前的规则文件时，启用会和它比较；比它放宽的内容要先确认。
        async Task Enable()
        {
            IPolicyCommands policy = Backend.Policy;
            PolicyView view = _view;
            IList<PolicyChange> changes = await Shell.Jobs.Run(delegate { return policy.Check(PolicyDocument.Open); });
            Action<IList<string>> save = delegate(IList<string> confirmed) { Save(PolicyDocument.Open, view.Revision, confirmed, "写入规则已启用。"); };
            if (new List<PolicyChange>(changes).Exists(delegate(PolicyChange x) { return x.Widens; }))
            {
                Shell.Open(new PolicyReviewDialog(Shell, "启用写入规则", view, changes, save));
                return;
            }
            save(new string[0]);
        }

        void Save(string document, string revision, IList<string> confirmed, string done)
        {
            IPolicyCommands policy = Backend.Policy;
            Forget(Change("正在保存写入规则", delegate { policy.Save(document, revision, confirmed); }, done));
        }

        void StartPause(IList<string> accounts, string reason)
        {
            IPolicyCommands policy = Backend.Policy;
            Forget(Change("正在暂停写入", delegate { policy.Pause(accounts, reason); }, "已暂停写入。"));
        }

        public void AskEdit(PolicyAccount account)
        {
            Shell.Open(new PolicyDialog(Shell, _view, account, Reviewer()));
        }

        // 对话框打开期间本页可能刷新，保存时按打开时看到的那一版核对。
        Func<string, string, Task> Reviewer()
        {
            PolicyView view = _view;
            return delegate(string title, string document) { return Review(view, title, document); };
        }

        /// <summary>先比较，再把改动列给用户确认，然后保存。</summary>
        Task Review(PolicyView view, string title, string document)
        {
            return Review(view, title, document, delegate(IList<string> confirmed) { Save(document, view.Revision, confirmed, "写入规则已保存，几秒内生效。"); });
        }

        async Task Review(PolicyView view, string title, string document, Action<IList<string>> save)
        {
            IPolicyCommands policy = Backend.Policy;
            IList<PolicyChange> changes = await Shell.Jobs.Run(delegate { return policy.Check(document); });
            if (changes.Count == 0)
            {
                throw new ToolException("规则未变更，无需保存。");
            }
            Shell.Open(new PolicyReviewDialog(Shell, title, view, changes, save));
        }

        async Task AskUndo()
        {
            IPolicyCommands policy = Backend.Policy;
            PolicyView view = _view;
            await Try(async delegate
            {
                string document = await Shell.Jobs.Run(delegate { return policy.Previous(); });
                await Review(view, "撤销上次修改", document, delegate(IList<string> confirmed)
                {
                    Forget(Change("正在撤销上次修改", delegate { policy.Undo(view.Revision, confirmed); }, "已恢复为上一版写入规则，几秒内生效。"));
                });
            });
        }

        Task AskUnlisted()
        {
            return Try(delegate { return Reviewer()("确认未单独设置的账套", PolicyDocument.Unlisted(_view.Document, !_view.UnlistedAllow)); });
        }

        async Task Try(Func<Task> work)
        {
            Notice = null;
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                Notice = new Notice(Level.Bad, Message(ex));
            }
        }
    }

    /// <summary>「写入已暂停」的提示，概览和写入控制共用。</summary>
    public static class PauseBanner
    {
        public static Notice Create(PageViewModel page, PolicyView view)
        {
            if (view == null || !view.Paused)
            {
                return null;
            }
            return new Notice(Level.Warn, PolicyTexts.Paused(view))
            {
                ActionText = "恢复写入", Action = new Command(delegate { Ask(page, view); }, delegate { return !page.Shell.Busy; })
            };
        }

        static void Ask(PageViewModel page, PolicyView view)
        {
            IPolicyCommands policy = page.Shell.Backend.Policy;
            string who = view.FrozenAll ? "全部账套" : "账套 " + string.Join(Texts.Separator, view.FrozenAccounts);
            page.Shell.Open(new ConfirmDialog(page.Shell, "恢复写入", "恢复写入", who + "将按写入规则重新接受写入。",
                delegate { PageViewModel.Forget(page.Change("正在恢复写入", delegate { policy.Resume(); }, "已恢复写入，几秒内生效。")); }));
        }
    }
}
