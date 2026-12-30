using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>主窗口：导航、当前安装、正在进行的操作和对话框。</summary>
    public sealed class ShellViewModel : Observable
    {
        readonly IBackendSource _source;
        readonly PageViewModel[] _all;
        Installation _installation;
        PageViewModel _page;
        DialogViewModel _dialog;
        string _activity;
        int _seconds;

        public ShellViewModel(IBackendSource source, IJobs jobs, IDesktop desktop)
        {
            _source = source;
            Jobs = jobs;
            Desktop = desktop;
            Installations = new List<Installation>(source.Find());
            _all = new PageViewModel[]
            {
                new OverviewViewModel(this), new KeysViewModel(this), new OidcViewModel(this),
                new AccessViewModel(this), new PolicyViewModel(this), new UsageViewModel(this), new EventsViewModel(this), new DiagnosticsViewModel(this),
                new DatabaseViewModel(this)
            };
            Requirement = MissingNotice(source.Missing());
            if (Installations.Count > 0)
            {
                _installation = Installations[0];
                Backend = source.Open(_installation);
            }
            OfferPages();
        }

        public IJobs Jobs { get; private set; }
        public IDesktop Desktop { get; private set; }
        public Backend Backend { get; private set; }
        public List<Installation> Installations { get; private set; }
        public PageViewModel[] Pages { get; private set; }

        /// <summary>缺少系统组件的提示，各页都显示。</summary>
        public Notice Requirement { get; private set; }

        public bool HasSeveral
        {
            get { return Installations.Count > 1; }
        }

        public Installation Installation
        {
            get { return _installation; }
            set
            {
                if (value == null || !Set(ref _installation, value, "Installation"))
                {
                    return;
                }
                Backend = _source.Open(value);
                foreach (PageViewModel page in _all)
                {
                    page.Reset();
                }
                OfferPages();
                if (_page != null && Array.IndexOf(Pages, _page) < 0)
                {
                    _page = Pages[0];
                }
                Changed("Page");
                OpenCurrent();
            }
        }

        /// <summary>按安装名或其中一个服务的名称选择安装；没有这个名称时保持不变。</summary>
        public void Select(string name)
        {
            string[] names = new string[] { name, name + "-api", name + "-events" };
            Installation = Installations.Find(delegate(Installation x)
            {
                return Array.Exists(names, delegate(string n)
                {
                    return Array.Exists(new string[] { x.BridgeService, x.ApiService, x.EventsService },
                        delegate(string service) { return string.Equals(service, n, StringComparison.OrdinalIgnoreCase); });
                });
            });
        }

        /// <summary>关闭对话框，切换到指定类型的页面。</summary>
        public T Show<T>() where T : PageViewModel
        {
            CloseDialog();
            T found = (T)Array.Find(Pages, delegate(PageViewModel x) { return x is T; });
            Page = found;
            return found;
        }

        public PageViewModel Page
        {
            get { return _page; }
            set
            {
                if (value != null && Set(ref _page, value, "Page"))
                {
                    OpenCurrent();
                }
            }
        }

        public DialogViewModel Dialog
        {
            get { return _dialog; }
            private set
            {
                Set(ref _dialog, value, "Dialog");
                Changed("HasDialog");
            }
        }

        public bool HasDialog
        {
            get { return _dialog != null; }
        }

        /// <summary>正在进行的操作；没有时为 null。同一时间只做一个会改动系统的操作。</summary>
        public string Activity
        {
            get { return _activity; }
        }

        public string ActivityTime
        {
            get { return "已用 " + Texts.Elapsed(_seconds); }
        }

        public bool Busy
        {
            get { return _activity != null; }
        }

        public void Tick()
        {
            if (Busy)
            {
                _seconds++;
                Changed("ActivityTime");
            }
            if (_dialog != null)
            {
                _dialog.Tick();
            }
        }

        public void Open(DialogViewModel dialog)
        {
            CloseDialog();
            Dialog = dialog;
        }

        public void CloseDialog()
        {
            DialogViewModel closing = _dialog;
            Dialog = null;
            if (closing != null)
            {
                closing.Closed();
            }
        }

        /// <summary>执行一个会改动系统的操作，期间底部显示进度，可以切换页面。</summary>
        public async Task<T> Run<T>(string activity, Func<T> work)
        {
            if (Busy)
            {
                throw new ToolException("正在进行其他操作，请等待完成。");
            }
            _seconds = 0;
            SetActivity(activity);
            try
            {
                return await Jobs.Run(work);
            }
            finally
            {
                SetActivity(null);
            }
        }

        void SetActivity(string text)
        {
            _activity = text;
            Changed("Activity", "ActivityTime", "Busy");
            CommandManager.InvalidateRequerySuggested();
        }

        void OfferPages()
        {
            Pages = Array.FindAll(_all, delegate(PageViewModel page) { return page.Offered(_installation); });
            Changed("Pages");
        }

        void OpenCurrent()
        {
            if (_page != null)
            {
                PageViewModel.Forget(_page.Open());
            }
        }

        Notice MissingNotice(MissingComponent missing)
        {
            if (missing == null)
            {
                return null;
            }
            Notice notice = new Notice(Level.Warn, "缺少 " + missing.Name + "（U8 连接服务依赖组件）。请从微软官方网站下载安装；安装后可能需要重新启动计算机，"
                + "重新启动期间 U8 服务中断，请在维护时段执行。");
            notice.ActionText = "复制下载地址";
            notice.Action = new Command(delegate { Desktop.Copy(missing.Url); });
            return notice;
        }
    }
}
