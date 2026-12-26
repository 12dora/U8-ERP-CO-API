using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    public sealed class KeyRow
    {
        public KeyRow(KeysViewModel page, KeyInfo key)
        {
            Key = key;
            Func<bool> idle = delegate { return !page.Shell.Busy; };
            Rotate = new Command(delegate { page.AskRotate(key); }, idle);
            Toggle = new Command(delegate { page.Toggle(key); }, idle);
            Delete = new Command(delegate { page.AskDelete(key); }, idle);
        }

        public KeyInfo Key { get; private set; }
        public ICommand Rotate { get; private set; }
        public ICommand Toggle { get; private set; }
        public ICommand Delete { get; private set; }

        public string Name
        {
            get { return Key.Name; }
        }

        string Rights
        {
            get { return Texts.Rights(Key); }
        }

        string Accounts
        {
            get { return Texts.Accounts(Key.Accounts); }
        }

        public string Expires
        {
            get { return Texts.Day(Key.ExpiresAt); }
        }

        /// <summary>第二行：权限和账套。</summary>
        public string Summary
        {
            get { return Rights + " · 账套：" + Accounts; }
        }

        public string LastUsed
        {
            get { return !Key.UsageKnown ? "未记录" : Key.LastUsedAt == null ? "没有用过" : Texts.Day(Key.LastUsedAt); }
        }

        /// <summary>有效但没有用过的密钥用提醒的颜色，便于清理。</summary>
        public bool Unused
        {
            get { return Key.State == "active" && Key.UsageKnown && Key.LastUsedAt == null; }
        }

        public string StateText
        {
            get { return Texts.KeyState(Key.State); }
        }

        public Level Level
        {
            get { return Texts.KeyLevel(Key.State); }
        }

        public string ToggleText
        {
            get { return Key.State == "disabled" ? "启用" : "停用"; }
        }

        /// <summary>鼠标停留时显示：密钥开头（便于对照调用方配置）和限制条件。</summary>
        public string Details
        {
            get
            {
                List<string> lines = new List<string>();
                lines.Add(Key.Name);
                lines.Add(Summary);
                lines.Add("密钥开头：u8co_" + Key.Id);
                lines.Add("新建日期：" + (Key.CreatedAt == null ? "未知" : Texts.Day(Key.CreatedAt)));
                if (Key.AllowOperators != null && Key.AllowOperators.Length > 0)
                {
                    lines.Add("限定操作员：" + string.Join(Texts.Separator, Key.AllowOperators));
                }
                if (Key.AllowedIps != null && Key.AllowedIps.Length > 0)
                {
                    lines.Add("限定计算机：" + string.Join(Texts.Separator, Key.AllowedIps));
                }
                return string.Join("\n", lines.ToArray());
            }
        }
    }

    public sealed class KeysViewModel : PageViewModel
    {
        List<KeyRow> _keys;

        public KeysViewModel(ShellViewModel shell)
            : base(shell, "调用方密钥", "Key")
        {
            Create = new Command(AskCreate, delegate { return Installed && !Shell.Busy; });
        }

        public ICommand Create { get; private set; }

        public List<KeyRow> Keys
        {
            get { return _keys; }
        }

        /// <summary>空清单时按钮在页面中间，标题栏不再重复。</summary>
        public bool ShowCreate
        {
            get { return Ready; }
        }

        bool Installed
        {
            get { return Backend != null && Backend.Installation.HasApi; }
        }

        public override void Reset()
        {
            base.Reset();
            _keys = null;
        }

        protected override async Task Load()
        {
            if (!Installed)
            {
                Show(null, new PageStatus("Key", "本机没有安装 API 服务", "调用方密钥在安装 API 服务的计算机上管理。"));
                return;
            }
            if (_keys == null)
            {
                Show(null, Loading());
            }
            Backend backend = Backend;
            IList<KeyInfo> list = await Shell.Jobs.Run(delegate { return backend.Keys.List(); });
            if (backend != Backend)
            {
                return;
            }
            List<KeyRow> rows = new List<KeyRow>();
            foreach (KeyInfo key in list)
            {
                rows.Add(new KeyRow(this, key));
            }
            Show(rows, rows.Count > 0 ? null : new PageStatus("Key", "还没有调用方密钥", "业务系统凭密钥调用接口。请为每个系统分别新建。")
            {
                ActionText = "新建密钥", Action = Create, Primary = true
            });
        }

        void Show(List<KeyRow> rows, PageStatus status)
        {
            _keys = rows;
            Status = status;
            Changed("Keys", "ShowCreate");
        }

        void AskCreate()
        {
            Shell.Open(new CreateKeyDialog(Shell, Backend.Keys, ShowToken));
        }

        public void AskRotate(KeyInfo key)
        {
            Shell.Open(new RotateKeyDialog(Shell, Backend.Keys, key, ShowToken));
        }

        void ShowToken(NewKey key)
        {
            Notice = null;
            Shell.Open(new TokenDialog(Shell, key));
            Forget(Reload());
        }

        public void Toggle(KeyInfo key)
        {
            IKeyCommands keys = Backend.Keys;
            if (key.State == "disabled")
            {
                Forget(Change("正在启用密钥", delegate { keys.SetDisabled(key.Id, false); }, "已启用「" + key.Name + "」的密钥。"));
                return;
            }
            Shell.Open(new ConfirmDialog(Shell, "停用密钥", "停用", "停用后，「" + key.Name + "」的调用会在几秒内被拒绝。需要时可以重新启用。",
                delegate
                {
                    Forget(Change("正在停用密钥", delegate { keys.SetDisabled(key.Id, true); }, "已停用「" + key.Name + "」的密钥。"));
                }) { Danger = true });
        }

        public void AskDelete(KeyInfo key)
        {
            IKeyCommands keys = Backend.Keys;
            Shell.Open(new ConfirmDialog(Shell, "删除密钥", "删除", "删除后，「" + key.Name + "」不能再用这个密钥调用接口。删除不能撤销。",
                delegate { Forget(Change("正在删除密钥", delegate { keys.Delete(key.Id); }, "已删除「" + key.Name + "」的密钥。")); }) { Danger = true });
        }
    }
}
