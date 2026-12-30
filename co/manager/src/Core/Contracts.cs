using System;
using System.Collections.Generic;
using System.Threading;

namespace U8CoManager
{
    public interface IServiceControl
    {
        ServiceStatus Status(ServiceKind kind);
        void Start(ServiceKind kind);
        void Stop(ServiceKind kind);
        void Restart(ServiceKind kind);
    }

    public interface IKeyCommands
    {
        IList<KeyInfo> List();
        NewKey Create(KeyRequest request);
        NewKey Rotate(RotateRequest request);
        void SetDisabled(string id, bool disabled);
        void Delete(string id);
    }

    public interface IBridgeCommands
    {
        /// <summary>本机的连接地址，填在 API 服务里。</summary>
        string Address();
        ErrorReport Errors(int count);

        /// <summary>最近 24 小时各台计算机的连接情况。</summary>
        PeerReport Peers();
        IList<CheckItem> CheckHost();
        IList<CheckItem> CheckConfig();
        IList<CheckItem> CheckComponents();
        string LoginCheck(LoginRequest request);
        void Diagnose(string file);

        /// <summary>生成可公开提交的兼容报告；版本号没有时传 null。</summary>
        void CompatReport(string file, string apiVersion, string managerVersion);
        void ExportConnection(ConnectionRequest request);

        /// <summary>为 Linux 主机生成授权码并等待其使用；testOnly 为真时只检查不启动监听。取消时终止进程并抛出 OperationCanceledException。</summary>
        void PairConnection(string clientAddress, bool testOnly, Action<PairEvent> onEvent, CancellationToken cancel);
    }

    /// <summary>账套、来源计算机和监听范围。两个服务的设置由同一个脚本一起改。</summary>
    public interface IAccessCommands
    {
        AccessSettings Read();
        void Save(AccessSettings before, AccessSettings after);
    }

    public interface IApiInfo
    {
        ListenInfo Listen();

        /// <summary>API 服务程序的版本号；读不到时为 null。</summary>
        string Version();

        /// <summary>API 服务与 U8 连接服务的连接。</summary>
        BridgeLink BridgeLink();

        /// <summary>读出 PFX 的主题和有效期，不保存。</summary>
        CertificateInfo ReadCertificate(string file, string password);

        /// <summary>替换 HTTPS 证书并重新启动 API 服务。</summary>
        void ImportCertificate(string file, string password);
        IList<CheckItem> CheckConfig();
    }

    /// <summary>对 API 服务公开接口的调用。</summary>
    public interface IApiCaller
    {
        /// <summary>返回任何状态码的应答；连接不上、超时或应答过大时抛出 ToolException，取消后抛出 OperationCanceledException。</summary>
        ApiReply Post(string url, string key, string body, CancellationToken cancel);
    }

    /// <summary>一套安装的全部外部命令。界面只经这里动系统。</summary>
    public sealed class Backend
    {
        public Backend()
        {
            AccountNames = new AccountNames();
        }

        public Installation Installation { get; set; }
        public IServiceControl Services { get; set; }
        public IKeyCommands Keys { get; set; }
        public IBridgeCommands Bridge { get; set; }
        public IApiInfo Api { get; set; }
        public IAccessCommands Access { get; set; }
        public IOidcCommands Oidc { get; set; }
        public IPolicyCommands Policy { get; set; }
        public IUsageCommands Usage { get; set; }
        public IMaintenance Maintenance { get; set; }
        public IDatabaseCommands Database { get; set; }
        public IAppServerCommands AppServer { get; set; }
        public IApiCaller Caller { get; set; }
        public IEventsCommands Events { get; set; }
        public AccountNames AccountNames { get; set; }
    }

    public interface IBackendSource
    {
        IList<Installation> Find();

        /// <summary>缺少的系统组件；齐全时为 null。</summary>
        MissingComponent Missing();

        Backend Open(Installation installation);
    }

    public sealed class MissingComponent
    {
        public string Name { get; set; }
        public string Url { get; set; }
    }

    /// <summary>与桌面有关的动作：剪贴板和保存对话框。</summary>
    public interface IDesktop
    {
        bool Copy(string text);
        /// <summary>没有选择时返回 null。</summary>
        string AskSave(string title, string filter, string name);

        string AskOpen(string title, string filter);
        void OpenFolder(string file);

        /// <summary>用记事本打开文本文件；打不开时返回 false。</summary>
        bool OpenText(string file);

        /// <summary>打开一个文件夹；不存在时返回 false。</summary>
        bool OpenDirectory(string path);

        /// <summary>用缺省浏览器打开网页；打不开时返回 false。</summary>
        bool OpenPage(string url);
    }
}
