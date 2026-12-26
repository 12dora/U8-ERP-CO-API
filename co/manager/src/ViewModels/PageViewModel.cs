using System;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>页面顶部的一条提示，可带一个按钮。</summary>
    public sealed class Notice
    {
        public Notice(Level level, string text)
        {
            Level = level;
            Text = text;
        }

        public Level Level { get; private set; }
        public string Text { get; private set; }
        public string ActionText { get; set; }
        public ICommand Action { get; set; }
        /// <summary>第二个按钮，排在第一个之后。</summary>
        public string MoreText { get; set; }
        public ICommand More { get; set; }
        public ICommand Close { get; set; }
    }

    /// <summary>代替页面内容的整页状态：读取中、没有内容、读取失败、服务已停止。</summary>
    public sealed class PageStatus
    {
        public PageStatus(string icon, string title, string text)
        {
            Icon = icon;
            Title = title;
            Text = text;
        }

        public string Icon { get; private set; }
        public string Title { get; private set; }
        public string Text { get; private set; }
        public string ActionText { get; set; }
        public ICommand Action { get; set; }

        /// <summary>按钮是否用主按钮样式。</summary>
        public bool Primary { get; set; }
    }

    public abstract class PageViewModel : Observable
    {
        Notice _notice;
        PageStatus _status;

        protected PageViewModel(ShellViewModel shell, string title, string icon)
        {
            Shell = shell;
            Title = title;
            Icon = icon;
            Refresh = new Command(delegate { Forget(Reload()); }, delegate { return !Shell.Busy; });
        }

        public ShellViewModel Shell { get; private set; }
        public string Title { get; private set; }
        public string Icon { get; private set; }
        public ICommand Refresh { get; private set; }

        public Notice Notice
        {
            get { return _notice; }
            set
            {
                if (value != null && value.Close == null)
                {
                    value.Close = new Command(delegate { Notice = null; });
                }
                Set(ref _notice, value, "Notice");
            }
        }

        public PageStatus Status
        {
            get { return _status; }
            protected set
            {
                Set(ref _status, value, "Status");
                Changed("Ready");
            }
        }

        public bool Ready
        {
            get { return _status == null; }
        }

        protected Backend Backend
        {
            get { return Shell.Backend; }
        }

        /// <summary>这套安装是否有本页；没有时导航里不显示。缺省是只装了事件推送服务时不显示。</summary>
        public virtual bool Offered(Installation installation)
        {
            return installation == null || installation.Callable;
        }

        /// <summary>切换到本页时调用。</summary>
        public virtual Task Open()
        {
            return Reload();
        }

        /// <summary>本页显示在窗口里时每秒调用一次。</summary>
        public virtual void Tick()
        {
        }

        /// <summary>换了安装，丢掉已有内容。</summary>
        public virtual void Reset()
        {
            Notice = null;
        }

        public async Task Reload()
        {
            if (Backend == null)
            {
                Status = new PageStatus("Service", "本机未安装接口服务", "请先运行安装程序，安装 U8 连接服务、API 服务或事件推送服务。");
                return;
            }
            Backend asked = Backend;
            try
            {
                await Load();
            }
            catch (Exception ex)
            {
                if (asked == Backend)
                {
                    Status = Failed(ex);
                }
            }
        }

        protected abstract Task Load();

        /// <summary>页面内容显示之后另行读取账套名称，读到后调用 show。读取慢或失败不影响页面。</summary>
        protected async Task LoadNames(Action show)
        {
            Backend backend = Backend;
            await Shell.Jobs.Run<object>(delegate
            {
                backend.AccountNames.Refresh();
                return null;
            });
            if (backend == Backend)
            {
                show();
            }
        }

        protected PageStatus Failed(Exception ex)
        {
            return new PageStatus("Error", "读取失败", Message(ex)) { ActionText = "重试", Action = Refresh };
        }

        protected static PageStatus Loading()
        {
            return new PageStatus("Clock", "正在读取", null);
        }

        /// <summary>执行一个改动，成功后显示 done 并刷新本页（有未保存的改动时保留）；失败时显示原因。</summary>
        public Task Change(string activity, Action work, string done)
        {
            return Change(activity, delegate
            {
                work();
                return Done(done, (string)null);
            });
        }

        /// <summary>同上；work 返回需要告诉用户的提醒，没有为 null。</summary>
        public Task Change(string activity, Func<string> work, string done)
        {
            return Change(activity, delegate { return Done(done, work()); });
        }

        /// <summary>同上；work 返回脚本的结果。</summary>
        public Task Change(string activity, Func<ScriptResult> work, string done)
        {
            return Change(activity, delegate { return Done(done, work()); });
        }

        async Task Change(string activity, Func<Notice> work)
        {
            Notice result;
            try
            {
                result = await Shell.Run(activity, work);
            }
            catch (Exception ex)
            {
                result = new Notice(Level.Bad, Message(ex));
            }
            await Open();
            Notice = result;
        }

        protected static Notice Done(string done, string warning)
        {
            return new Notice(warning == null ? Level.Good : Level.Warn, done + warning);
        }

        protected static Notice Done(string done, ScriptResult result)
        {
            return new Notice(result.HasWarnings ? Level.Warn : Level.Good, result.Message(done));
        }

        /// <summary>成功保存文件后，提示条上带「打开文件夹」。</summary>
        protected void OfferFolder(string file)
        {
            if (Notice.Level == Level.Good)
            {
                Notice = new Notice(Level.Good, Notice.Text)
                {
                    ActionText = "打开文件夹", Action = new Command(delegate { Shell.Desktop.OpenFolder(file); })
                };
            }
        }

        public static string Message(Exception ex)
        {
            return ex is ToolException ? ex.Message : "操作未完成：" + ex.Message;
        }

        /// <summary>界面事件启动的任务，任务自己处理全部错误。</summary>
        public static async void Forget(Task task)
        {
            await task;
        }
    }
}
