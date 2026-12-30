using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace U8CoManager
{
    /// <summary>直接在当前线程执行；Hold 为真时永不完成，用来画「正在进行」的状态。</summary>
    public sealed class SampleJobs : IJobs
    {
        public bool Hold { get; set; }

        public Task<T> Run<T>(Func<T> work)
        {
            TaskCompletionSource<T> done = new TaskCompletionSource<T>();
            if (Hold)
            {
                return done.Task;
            }
            try
            {
                done.SetResult(work());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
            return done.Task;
        }
    }

    public sealed class SampleDesktop : IDesktop
    {
        public bool Copy(string text)
        {
            return true;
        }

        public string AskSave(string title, string filter, string name)
        {
            return null;
        }

        public string AskOpen(string title, string filter)
        {
            return null;
        }

        public void OpenFolder(string file)
        {
        }

        public bool OpenText(string file)
        {
            return true;
        }

        public bool OpenDirectory(string path)
        {
            return true;
        }

        public bool OpenPage(string url)
        {
            return true;
        }
    }

    /// <summary>画示例图用的虚构数据，不接触本机。字段改变示例的情形。</summary>
    public sealed partial class Sample : IBackendSource, IServiceControl, IKeyCommands, IBridgeCommands, IApiInfo, IAccessCommands, IOidcCommands,
        IPolicyCommands, IUsageCommands, IMaintenance
    {
        /// <summary>示例中各服务的版本，与本工具相同。</summary>
        public static readonly string Release = typeof(Sample).Assembly.GetName().Version.ToString(3);

        public bool Bridge = true;
        public bool Api = true;
        public bool Several;
        public bool NoInstallation;
        public bool LacksFramework;
        public bool BridgeStopped;
        public bool BridgeSick;
        public bool Empty;
        public bool Network = true;
        public bool NoCertificate;
        public bool NoAccountNames;
        public bool LongAccountName;
        public string Fail;
        public string StartError;
        public Level Checks = Level.Warn;

        public IList<Installation> Find()
        {
            List<Installation> found = new List<Installation>();
            if (NoInstallation)
            {
                return found;
            }
            found.Add(new Installation { Name = "u8co", BridgeService = Bridge ? "u8co" : null, ApiService = Api ? "u8co-api" : null, EventsService = Events ? "u8co-events" : null });
            if (Several)
            {
                found.Add(new Installation { Name = "u8co-test", BridgeService = "u8co-test" });
            }
            return found;
        }

        public MissingComponent Missing()
        {
            return LacksFramework ? new MissingComponent { Name = ".NET Framework 4.8", Url = "https://example.com/" } : null;
        }

        public Backend Open(Installation installation)
        {
            return new Backend
            {
                Installation = installation, Services = this, Keys = this, Bridge = this, Api = this, Access = this, Oidc = this, Policy = this,
                Usage = this, Maintenance = this, Database = this, AppServer = this, Caller = this, Events = this,
                AccountNames = new AccountNames(ReadAccountNames)
            };
        }

        Dictionary<string, string> ReadAccountNames()
        {
            if (NoAccountNames || (!Bridge && !Api))
            {
                return null;
            }
            return new Dictionary<string, string>
            {
                { "801", LongAccountName ? "示例精密制造与供应链综合服务集团股份有限公司华东区域智能装备研发与生产基地分公司" : "示例制造有限公司" },
                { "802", "示例商贸有限公司" },
                { "803", "示例科技有限公司" }
            };
        }

        void Check()
        {
            if (Fail != null)
            {
                throw new ToolException(Fail);
            }
        }

        public ServiceStatus Status(ServiceKind kind)
        {
            Check();
            if (kind == ServiceKind.Bridge && BridgeStopped)
            {
                return new ServiceStatus { State = RunState.Stopped, Version = Release };
            }
            if (kind == ServiceKind.Events && EventsStopped)
            {
                return new ServiceStatus { State = RunState.Stopped, Version = "0.3.0" };
            }
            return new ServiceStatus { State = RunState.Running, Healthy = !(kind == ServiceKind.Bridge && BridgeSick), Version = Release };
        }

        public void Start(ServiceKind kind)
        {
            Check();
        }

        public void Stop(ServiceKind kind)
        {
            Check();
        }

        public void Restart(ServiceKind kind)
        {
            Check();
        }

        public string Address()
        {
            return "http://192.0.2.20:18089/u8co";
        }

        public ErrorReport Errors(int count)
        {
            ErrorReport report = new ErrorReport { StartError = StartError };
            if (Empty)
            {
                return report;
            }
            report.Items.Add(new ErrorEntry { Time = "2026-01-15 10:42:07", Code = "login_failed", Path = "/u8co/v1/login-check", Account = "801", Operator = "op002" });
            report.Items.Add(new ErrorEntry { Time = "2026-01-15 09:18:33", Code = "account_not_allowed", Path = "/u8co/v1/vouchers/create", Account = "803", Operator = "op001" });
            report.Items.Add(new ErrorEntry { Time = "2026-01-14 16:05:51", Code = "u8_license_full", Path = "/u8co/v1/vouchers/verify", Account = "801", Operator = "op001" });
            return report;
        }

        public IList<KeyInfo> List()
        {
            Check();
            List<KeyInfo> keys = new List<KeyInfo>();
            if (Empty)
            {
                return keys;
            }
            keys.Add(Key("app-a", "active", new string[] { "801", "802" }, null));
            keys.Add(Key("app-b", "active", null, new DateTime(2027, 1, 1, 4, 0, 0, DateTimeKind.Utc)));
            keys[1].Write = false;
            keys[1].Mgmt = true;
            keys[0].LastUsedAt = new DateTime(2026, 1, 15, 2, 0, 0, DateTimeKind.Utc);
            keys.Add(Key("warehouse-board-and-shipping-notice-shared-application-test", "disabled", new string[] { "801", "802", "803", "998", "999" }, null));
            keys.Add(Key("app-c", "expired", new string[] { "803" }, new DateTime(2025, 12, 31, 4, 0, 0, DateTimeKind.Utc)));
            return keys;
        }

        public KeyInfo Key(string name, string state, string[] accounts, DateTime? expires)
        {
            return new KeyInfo
            {
                Id = "0123456789abcdef", Name = name, State = state, Read = true, Write = true, Accounts = accounts, ExpiresAt = expires,
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), UsageKnown = !StatsOff
            };
        }

        public NewKey Create(KeyRequest request)
        {
            Check();
            return Token(request.Name);
        }

        public NewKey Rotate(RotateRequest request)
        {
            Check();
            return Token("app-a");
        }

        public NewKey Token(string name)
        {
            return new NewKey { Key = Key(name, "active", null, null), Token = "u8co_0123456789abcdef_" + new string('x', 43) };
        }

        public void SetDisabled(string id, bool disabled)
        {
            Check();
        }

        public void Delete(string id)
        {
            Check();
        }

        public string Version()
        {
            return "0.3.0";
        }

        public ListenInfo Listen()
        {
            Check();
            if (NoCertificate)
            {
                return new ListenInfo { Address = "http://192.0.2.20:18090", Certificate = "未配置，密钥将明文传输", CertificateLevel = Level.Bad };
            }
            return Network
                ? new ListenInfo { Address = "https://192.0.2.20:18090", Certificate = "有效期至 2027-01-01", CertificateLevel = Level.Good }
                : new ListenInfo { Address = "http://127.0.0.1:18090", Certificate = "未配置", CertificateLevel = Level.Neutral };
        }

        public CertificateInfo ReadCertificate(string file, string password)
        {
            Check();
            return new CertificateInfo { Subject = "u8co.example.com", Validity = "2026-01-01 至 2028-01-01" };
        }

        public void ImportCertificate(string file, string password)
        {
            Check();
        }

        public void ExportConnection(ConnectionRequest request)
        {
            Check();
        }

        AccessSettings IAccessCommands.Read()
        {
            Check();
            AccessSettings settings = new AccessSettings { Network = Api && Network };
            if (Empty)
            {
                return settings;
            }
            settings.Accounts.Add(new AccountAccess { Account = "801" });
            settings.Accounts.Add(new AccountAccess { Account = "802", ReadOnly = true });
            settings.BridgeClients.Add("127.0.0.1");
            settings.WritePermission = "enforce";
            settings.ApiClients.Add("192.0.2.10");
            settings.ApiClients.Add("192.0.2.11");
            return settings;
        }

        public Action<AccessSettings, AccessSettings> AccessSaveAction;

        public void Save(AccessSettings before, AccessSettings after)
        {
            Check();
            if (AccessSaveAction != null)
            {
                AccessSaveAction(before, after);
            }
        }

        public IList<CheckItem> CheckHost()
        {
            List<CheckItem> items = new List<CheckItem>();
            items.Add(new CheckItem("操作系统", Level.Good, "Windows Server 2022（10.0.20348）"));
            items.Add(new CheckItem(".NET Framework", Checks == Level.Bad ? Level.Bad : Level.Good, Checks == Level.Bad ? "需要 4.8 或更高版本，当前为 4.6.2。从 Microsoft 官方网站下载安装，安装后可能需要重启。" : "4.8"));
            items.Add(new CheckItem("U8 安装目录", Level.Good, "C:\\U8SOFT"));
            items.Add(new CheckItem("U8 版本", Checks == Level.Good ? Level.Good : Level.Warn, Checks == Level.Good ? "U8 V18.0" : "U8 V16.5 未经验证，本项目在 U8 V18.0 上开发和测试；请先在测试账套上复核"));
            items.Add(new CheckItem("U8 应用服务", Checks == Level.Good ? Level.Good : Level.Warn, Checks == Level.Good ? "U8 应用服务 U8FAGHttpPool 正在运行" : "U8 应用服务 U8FAGHttpPool 未运行，影响总账、应收应付、存货核算凭证的保存与月末结账；请在 Windows 服务中启动 U8FAGHttpPool"));
            items.Add(new CheckItem("加密服务器", Checks == Level.Good ? Level.Good : Level.Warn, Checks == Level.Good ? "192.0.2.20" : "没有读取到登记的加密服务器地址。请在 U8 应用服务器配置工具中确认。"));
            return items;
        }

        IList<CheckItem> IBridgeCommands.CheckConfig()
        {
            return new CheckItem[] { new CheckItem("配置文件", Level.Good, "可用") };
        }

        IList<CheckItem> IApiInfo.CheckConfig()
        {
            return new CheckItem[] { new CheckItem("配置文件", Level.Good, "可用") };
        }

        public IList<CheckItem> CheckComponents()
        {
            if (Checks == Level.Bad)
            {
                return new CheckItem[] { new CheckItem("销售单据", Level.Bad, "组件与接口程序不匹配，涉及 5 个接口") };
            }
            return new CheckItem[] { new CheckItem("组件接口", Level.Good, "全部匹配") };
        }

        public string LoginCheck(LoginRequest request)
        {
            Check();
            if (GuideLoginFails)
            {
                throw new ToolException("登录失败：操作员或密码不正确。");
            }
            return "登录成功：op001 张三";
        }

        public void Diagnose(string file)
        {
            Check();
        }

        public void CompatReport(string file, string apiVersion, string managerVersion)
        {
            Check();
        }
    }
}
