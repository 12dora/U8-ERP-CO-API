using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace U8CoManager
{
    public enum Level
    {
        Neutral,
        Good,
        Warn,
        Bad
    }

    public enum RunState
    {
        Missing,
        Stopped,
        Running,
        Changing
    }

    public enum ServiceKind
    {
        Bridge,
        Api,
        Events
    }

    /// <summary>本机的一套安装：U8 连接服务和同组的 API 服务、事件推送服务，至少有一个。</summary>
    public sealed class Installation
    {
        public string Name { get; set; }
        public string BridgeService { get; set; }
        public string BridgeExe { get; set; }
        public string BridgeRoot { get; set; }
        public string ApiService { get; set; }
        public string ApiExe { get; set; }
        public string ApiRoot { get; set; }
        public string EventsService { get; set; }
        public string EventsExe { get; set; }
        public string EventsRoot { get; set; }

        public bool HasBridge
        {
            get { return BridgeService != null; }
        }

        public bool HasApi
        {
            get { return ApiService != null; }
        }

        public bool HasEvents
        {
            get { return EventsService != null; }
        }

        /// <summary>有供业务系统调用的服务；只装了事件推送服务时为假，与调用有关的内容不显示。</summary>
        public bool Callable
        {
            get { return HasBridge || HasApi; }
        }

        public override string ToString()
        {
            return Name;
        }
    }

    public sealed class ServiceStatus
    {
        public RunState State { get; set; }

        /// <summary>服务在运行时的健康检查结果；没有查到为 null。</summary>
        public bool? Healthy { get; set; }

        public string Version { get; set; }
    }

    public sealed class ErrorEntry
    {
        public string Time { get; set; }
        public string Path { get; set; }
        public string Code { get; set; }
        public string Account { get; set; }
        public string Operator { get; set; }

        public string CodeText
        {
            get { return ErrorTexts.Code(Code) ?? Code; }
        }

        public string PathText
        {
            get { return ErrorTexts.Operation(Path) ?? Path; }
        }
    }

    public sealed class ErrorReport
    {
        public ErrorReport()
        {
            Items = new List<ErrorEntry>();
        }

        /// <summary>上次启动失败的原因；没有为 null。</summary>
        public string StartError { get; set; }

        public List<ErrorEntry> Items { get; private set; }
    }

    public sealed class KeyInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string State { get; set; }
        public bool Read { get; set; }
        public bool Write { get; set; }
        public bool Mgmt { get; set; }

        /// <summary>null 表示全部账套。</summary>
        public string[] Accounts { get; set; }

        public string[] AllowedIps { get; set; }
        public string[] AllowOperators { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public DateTime? CreatedAt { get; set; }

        /// <summary>有调用记录可查；为假时不知道最近使用时间。</summary>
        public bool UsageKnown { get; set; }

        /// <summary>null 表示记录保留期内没有用过。</summary>
        public DateTime? LastUsedAt { get; set; }
    }

    public sealed class KeyRequest
    {
        /// <summary>调用方名称的格式，与新建密钥的命令相同。</summary>
        public const string NameRule = "以字母开头，可含数字、_ 和 -，最多 63 个字符";

        static readonly Regex NameForm = new Regex("^[A-Za-z][A-Za-z0-9_-]{0,62}\\z", RegexOptions.CultureInvariant);

        public static bool NameAllowed(string name)
        {
            return NameForm.IsMatch((name ?? "").Trim());
        }

        public string Name { get; set; }
        public bool Read { get; set; }
        public bool Write { get; set; }
        public bool Mgmt { get; set; }
        public bool Stats { get; set; }
        public bool PermEvaluate { get; set; }
        public bool AccountOps { get; set; }
        public bool OnBehalf { get; set; }
        public string Accounts { get; set; }
        public string Operators { get; set; }
        public string Clients { get; set; }

        /// <summary>null 表示长期有效。</summary>
        public int? Days { get; set; }
    }

    public sealed class RotateRequest
    {
        public string Id { get; set; }

        /// <summary>原密钥还能用多少小时；null 表示不变。</summary>
        public int? OldHours { get; set; }

        /// <summary>原密钥有到期时间时必须说明新密钥的有效期。</summary>
        public bool HadExpiry { get; set; }

        public int? Days { get; set; }
    }

    public sealed class NewKey
    {
        public KeyInfo Key { get; set; }
        public string Token { get; set; }
    }

    public sealed class AccountAccess
    {
        public string Account { get; set; }
        public bool ReadOnly { get; set; }
    }

    public sealed class AccessSettings
    {
        public AccessSettings()
        {
            Accounts = new List<AccountAccess>();
            BridgeClients = new List<string>();
            ApiClients = new List<string>();
        }

        public List<AccountAccess> Accounts { get; private set; }

        /// <summary>允许访问 U8 连接服务的计算机。</summary>
        public List<string> BridgeClients { get; private set; }

        /// <summary>写入前检查操作员的 U8 功能权限：off、log、enforce；没有安装 U8 连接服务时为 null。</summary>
        public string WritePermission { get; set; }

        /// <summary>允许访问 API 服务的计算机，只在 Network 时有意义。</summary>
        public List<string> ApiClients { get; private set; }

        /// <summary>API 服务是否允许其他计算机访问。</summary>
        public bool Network { get; set; }
    }

    /// <summary>API 服务的地址和证书情况，只用于显示。</summary>
    public sealed class ListenInfo
    {
        public string Address { get; set; }

        /// <summary>证书上的主机名；没有证书或不是具体的主机名时为 null。</summary>
        public string CertificateHost { get; set; }
        public string Certificate { get; set; }
        public Level CertificateLevel { get; set; }
    }

    public sealed class CheckItem
    {
        public CheckItem(string name, Level level, string text)
        {
            Name = name;
            Level = level;
            Text = text;
        }

        public string Name { get; private set; }
        public Level Level { get; private set; }
        public string Text { get; private set; }

        public string LevelText
        {
            get { return Texts.CheckLevel(Level); }
        }
    }

    public sealed class LoginRequest
    {
        public string Account { get; set; }
        public string Year { get; set; }
        public string Operator { get; set; }
        public string Password { get; set; }
        public string Date { get; set; }

        public LoginRequest Copy()
        {
            return (LoginRequest)MemberwiseClone();
        }

        /// <summary>年度和登录日期取今天。</summary>
        public static LoginRequest Today()
        {
            return new LoginRequest
            {
                Year = DateTime.Today.Year.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Date = DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            };
        }
    }

    /// <summary>命令或服务返回的、可以直接显示给用户的错误。</summary>
    public sealed class ToolException : Exception
    {
        public ToolException(string message)
            : this(message, null)
        {
        }

        public ToolException(string message, string code)
            : base(message)
        {
            Code = code;
        }

        /// <summary>命令给出的错误代码；没有为 null。</summary>
        public string Code { get; private set; }
    }
}
