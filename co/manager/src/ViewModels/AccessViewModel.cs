using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    public sealed class AccountRow : Observable
    {
        readonly Action _changed;
        bool _readOnly;
        string _name;

        public AccountRow(AccountAccess item, string name, Action changed, Action<AccountRow> remove)
        {
            Account = item.Account;
            _name = name;
            _readOnly = item.ReadOnly;
            _changed = changed;
            Remove = new Command(delegate { remove(this); });
        }

        public string Account { get; private set; }

        /// <summary>未知时为 null。</summary>
        public string Name
        {
            get { return _name; }
            set
            {
                Set(ref _name, value, "Name");
                Changed("HasName");
            }
        }

        public bool HasName
        {
            get { return Name != null; }
        }


        public ICommand Remove { get; private set; }

        /// <summary>下拉框的序号：0 只读，1 可读写。</summary>
        public int Mode
        {
            get { return _readOnly ? 0 : 1; }
            set
            {
                if (Set(ref _readOnly, value == 0, "Mode"))
                {
                    _changed();
                }
            }
        }

        public bool ReadOnly
        {
            get { return _readOnly; }
        }
    }

    public sealed class ClientRow
    {
        public ClientRow(string address, Action<ClientRow> remove)
        {
            Address = address;
            Remove = new Command(delegate { remove(this); });
        }

        public string Address { get; private set; }
        public ICommand Remove { get; private set; }
    }

    /// <summary>一个服务的「允许访问的计算机」清单。</summary>
    public sealed class ClientList : Observable
    {
        readonly Action _changed;

        public ClientList(ShellViewModel shell, string service, Action changed)
        {
            _changed = changed;
            Rows = new ObservableCollection<ClientRow>();
            Add = new Command(delegate { shell.Open(new AddClientDialog(shell, service, Put)); }, delegate { return !shell.Busy; });
        }

        public ObservableCollection<ClientRow> Rows { get; private set; }
        public ICommand Add { get; private set; }

        public bool Empty
        {
            get { return Rows.Count == 0; }
        }

        public void Fill(IEnumerable<string> addresses)
        {
            Rows.Clear();
            foreach (string address in addresses)
            {
                Rows.Add(new ClientRow(address, Remove));
            }
            Changed("Empty");
        }

        public void CopyTo(List<string> target)
        {
            foreach (ClientRow row in Rows)
            {
                target.Add(row.Address);
            }
        }

        public bool Include(string address)
        {
            foreach (ClientRow row in Rows)
            {
                if (string.Equals(row.Address, address, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            Rows.Add(new ClientRow(address, Remove));
            Changed("Empty");
            return true;
        }

        public void Put(string address)
        {
            if (!Include(address))
            {
                throw new ToolException(address + " 已在清单中。");
            }
            _changed();
        }

        void Remove(ClientRow row)
        {
            Rows.Remove(row);
            Changed("Empty");
            _changed();
        }
    }

    public sealed class AccessViewModel : PageViewModel
    {
        readonly List<string> _allowedWhileLoading = new List<string>();
        AccessSettings _saved;
        ListenInfo _listen;
        int _loads;
        bool _dirty;
        bool _network;
        string _writePermission;

        public AccessViewModel(ShellViewModel shell)
            : base(shell, "账套与访问", "Shield")
        {
            Accounts = new ObservableCollection<AccountRow>();
            BridgeClients = new ClientList(shell, Texts.Service(ServiceKind.Bridge), Touch);
            ApiClients = new ClientList(shell, Texts.Service(ServiceKind.Api), Touch);
            Func<bool> idle = delegate { return !Shell.Busy; };
            Func<bool> dirty = delegate { return _dirty && !Shell.Busy; };
            Save = new Command(AskSave, dirty);
            Undo = new Command(delegate { Fill(_saved); }, dirty);
            ImportCertificate = new Command(delegate { Shell.Open(new CertificateDialog(Shell, Backend.Api, InstallCertificate)); }, idle);
            ConnectLinux = new Command(delegate { OpenLinuxConnect(null); }, idle);
            ExportConnection = new Command(delegate { Shell.Open(new ConnectionDialog(Shell, Export)); }, idle);
            AddAccount = new Command(delegate { Shell.Open(new AddAccountDialog(Shell, PutAccount)); }, idle);
        }

        public ObservableCollection<AccountRow> Accounts { get; private set; }
        public ClientList BridgeClients { get; private set; }
        public ClientList ApiClients { get; private set; }
        public ICommand Save { get; private set; }
        public ICommand Undo { get; private set; }
        public ICommand AddAccount { get; private set; }
        public ICommand ImportCertificate { get; private set; }
        public ICommand ConnectLinux { get; private set; }
        public ICommand ExportConnection { get; private set; }

        public ListenInfo Listen
        {
            get { return _listen; }
        }

        public bool HasBridge
        {
            get { return Backend != null && Backend.Installation.HasBridge; }
        }

        public bool HasApi
        {
            get { return _listen != null; }
        }

        /// <summary>下拉框的序号：0 仅本机，1 其他计算机也可访问。</summary>
        public int Scope
        {
            get { return _network ? 1 : 0; }
            set
            {
                if (Set(ref _network, value == 1, "Scope"))
                {
                    Changed("Network");
                    Touch();
                }
            }
        }

        public bool Network
        {
            get { return _network; }
        }

        /// <summary>写入前检查功能权限的下拉框序号，顺序见 AccessDiff.PermissionModes。</summary>
        public int WritePermission
        {
            get { return Array.IndexOf(AccessDiff.PermissionModes, _writePermission); }
            set
            {
                if (value >= 0 && Set(ref _writePermission, AccessDiff.PermissionModes[value], "WritePermission"))
                {
                    Touch();
                }
            }
        }

        public bool NoAccounts
        {
            get { return Accounts.Count == 0; }
        }

        public bool Dirty
        {
            get { return _dirty; }
        }

        public override Task Open()
        {
            return _dirty ? Task.FromResult(true) : Reload();
        }

        public override void Reset()
        {
            base.Reset();
            _saved = null;
            _listen = null;
            _loads = 0;
            _allowedWhileLoading.Clear();
            SetDirty(false);
        }

        protected override async Task Load()
        {
            if (_saved == null)
            {
                Status = Loading();
            }
            Backend backend = Backend;
            AccessSettings settings = null;
            ListenInfo listen = null;
            _loads++;
            try
            {
                await Shell.Jobs.Run<object>(delegate
                {
                    settings = backend.Access.Read();
                    listen = backend.Installation.HasApi ? backend.Api.Listen() : null;
                    return null;
                });
            }
            finally
            {
                if (backend == Backend)
                {
                    _loads--;
                }
            }
            if (backend != Backend)
            {
                return;
            }
            MergeAllowedWhileLoading(settings);
            _saved = settings;
            _listen = listen;
            Fill(settings);
            Status = null;
            Changed("Listen", "HasBridge", "HasApi");
            Forget(LoadNames(ShowNames));
        }

        // 只更新名称，保留此时已做的改动。
        void ShowNames()
        {
            foreach (AccountRow row in Accounts)
            {
                row.Name = Backend.AccountNames.Name(row.Account);
            }
        }

        void Fill(AccessSettings settings)
        {
            AccountNames names = Backend == null ? null : Backend.AccountNames;
            Accounts.Clear();
            foreach (AccountAccess item in settings.Accounts)
            {
                Accounts.Add(new AccountRow(item, names == null ? null : names.Name(item.Account), Touch, RemoveAccount));
            }
            BridgeClients.Fill(settings.BridgeClients);
            ApiClients.Fill(settings.ApiClients);
            _network = settings.Network;
            _writePermission = settings.WritePermission;
            Changed("Scope", "Network", "WritePermission");
            SetDirty(false);
        }

        public void PutAccount(AccountAccess item)
        {
            foreach (AccountRow row in Accounts)
            {
                if (row.Account == item.Account)
                {
                    throw new ToolException("账套 " + item.Account + " 已在清单中。");
                }
            }
            Accounts.Add(new AccountRow(item, Backend.AccountNames.Name(item.Account), Touch, RemoveAccount));
            Touch();
        }

        void RemoveAccount(AccountRow row)
        {
            Accounts.Remove(row);
            Touch();
        }

        void Touch()
        {
            SetDirty(AccessDiff.Describe(_saved, Current()).Length > 0);
        }

        void SetDirty(bool value)
        {
            _dirty = value;
            Changed("Dirty", "NoAccounts");
            CommandManager.InvalidateRequerySuggested();
        }

        AccessSettings Current()
        {
            AccessSettings now = new AccessSettings();
            foreach (AccountRow row in Accounts)
            {
                now.Accounts.Add(new AccountAccess { Account = row.Account, ReadOnly = row.ReadOnly });
            }
            BridgeClients.CopyTo(now.BridgeClients);
            ApiClients.CopyTo(now.ApiClients);
            now.Network = _network;
            now.WritePermission = _writePermission;
            return now;
        }

        void InstallCertificate(string file, string password)
        {
            IApiInfo api = Backend.Api;
            Forget(Change("正在导入证书并重新启动 API 服务", delegate { api.ImportCertificate(file, password); }, "证书已导入并生效。"));
        }

        /// <summary>打开「连接 Linux 主机」对话框，生成授权码时允许的地址同步写入已保存和编辑中的来源清单。</summary>
        public void OpenLinuxConnect(string initialAddress)
        {
            Backend backend = Backend;
            Shell.Open(new LinuxConnectDialog(Shell, backend, initialAddress, delegate(string address)
            {
                RecordBridgeClient(backend, address);
            }));
        }

        void RecordBridgeClient(Backend backend, string address)
        {
            if (backend != Backend || string.IsNullOrWhiteSpace(address))
            {
                return;
            }
            string client = address.Trim();
            if (_loads > 0)
            {
                AddMissing(_allowedWhileLoading, client);
            }
            if (_saved == null)
            {
                return;
            }
            AddMissing(_saved.BridgeClients, client);
            BridgeClients.Include(client);
            Touch();
        }

        void MergeAllowedWhileLoading(AccessSettings settings)
        {
            foreach (string client in _allowedWhileLoading)
            {
                AddMissing(settings.BridgeClients, client);
            }
            if (_loads == 0)
            {
                _allowedWhileLoading.Clear();
            }
        }

        static void AddMissing(List<string> list, string address)
        {
            if (!list.Exists(delegate(string item) { return string.Equals(item, address, StringComparison.OrdinalIgnoreCase); }))
            {
                list.Add(address);
            }
        }

        public void Export(ConnectionRequest request)
        {
            Forget(ExportTo(request));
        }

        async Task ExportTo(ConnectionRequest request)
        {
            IBridgeCommands bridge = Backend.Bridge;
            await Change("正在导出连接文件", delegate { bridge.ExportConnection(request); },
                "连接文件已保存至 " + request.File + "。文件包含连接密钥，在目标计算机上导入后请删除。");
            OfferFolder(request.File);
        }

        void AskSave()
        {
            AccessSettings now = Current();
            Shell.Open(new ConfirmDialog(Shell, "保存账套与访问设置", "保存并重新启动", "接口服务将重新启动，重启期间调用将失败。改动：",
                delegate { Forget(Apply(now)); })
            {
                Items = AccessDiff.Describe(_saved, now, Backend.AccountNames)
            });
        }

        // 保存失败时保留用户的改动，便于改正后重试；成功后重新读取。
        async Task Apply(AccessSettings now)
        {
            IAccessCommands access = Backend.Access;
            AccessSettings before = _saved;
            try
            {
                await Shell.Run<object>("正在保存设置并重新启动服务", delegate
                {
                    access.Save(before, now);
                    return null;
                });
            }
            catch (Exception ex)
            {
                Notice = new Notice(Level.Bad, Message(ex));
                return;
            }
            await Reload();
            Notice = new Notice(Level.Good, "设置已保存并生效。");
        }
    }
}
