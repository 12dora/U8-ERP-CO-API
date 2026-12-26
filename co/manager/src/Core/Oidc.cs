using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>权限在令牌里的给出方式。</summary>
    public enum RightsKind
    {
        Scope,
        Role,
        Claim
    }

    public enum AccountsKind
    {
        All,
        Listed,
        Token
    }

    /// <summary>一个身份提供方的完整设置，列表和编辑共用。</summary>
    public sealed class OidcEntry
    {
        public string Name { get; set; }
        public string Issuer { get; set; }
        public string Audience { get; set; }
        public bool Disabled { get; set; }

        /// <summary>由环境变量设置，不能在这里修改。</summary>
        public bool FromEnvironment { get; set; }

        public RightsKind Rights { get; set; }
        public string Read { get; set; }
        public string Write { get; set; }
        public string Mgmt { get; set; }
        public string RolesClaim { get; set; }
        public AccountsKind AccountsFrom { get; set; }
        public string Accounts { get; set; }
        public string AccountsClaim { get; set; }
        public string KeysUrl { get; set; }
        public string Algorithms { get; set; }
        public string AllowOperators { get; set; }
        public string DenyOperators { get; set; }
        public bool Stats { get; set; }
        public bool PermEvaluate { get; set; }
        public bool AccountOps { get; set; }
        public bool OnBehalf { get; set; }

        public string RightsText
        {
            get { return Rights == RightsKind.Scope ? "令牌范围" : Rights == RightsKind.Role ? "角色" : "声明"; }
        }

        public string AccountsText
        {
            get
            {
                string listed = string.Join(Texts.Separator, Texts.Split(Accounts));
                return AccountsFrom == AccountsKind.Token ? "由令牌决定" : listed.Length == 0 ? "全部" : listed;
            }
        }

        public OidcEntry Copy()
        {
            return (OidcEntry)MemberwiseClone();
        }
    }

    /// <summary>常见身份提供方的地址写法和权限给出方式。</summary>
    public sealed class OidcPreset
    {
        public string Name { get; set; }
        public string IssuerPattern { get; set; }
        public string AudiencePattern { get; set; }

        /// <summary>选中后带出的权限设置。</summary>
        public OidcEntry Start { get; set; }

        public string Hint { get; set; }

        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>一次测试的结论和逐项内容。</summary>
    public sealed class OidcResult
    {
        public OidcResult()
        {
            Lines = new List<KeyValuePair<string, string>>();
        }

        public bool Good { get; set; }
        public string Text { get; set; }

        /// <summary>提供方自己写明的地址，与填写的可能差一个斜杠；保存时以它为准。</summary>
        public string Issuer { get; set; }

        public List<KeyValuePair<string, string>> Lines { get; private set; }

        public Level Level
        {
            get { return Good ? Level.Good : Level.Bad; }
        }

        public void Add(string name, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                Lines.Add(new KeyValuePair<string, string>(name, value));
            }
        }
    }

    public interface IOidcCommands
    {
        IList<OidcEntry> List();
        IList<OidcPreset> Presets();

        // 四个改动命令返回需要告诉用户的提醒，没有为 null。
        string Add(OidcEntry entry);
        string Update(OidcEntry before, OidcEntry after);
        string SetDisabled(string name, bool disabled);
        string Delete(string name);

        OidcResult Discover(string issuer);
        OidcResult TestToken(string token);
    }
}
