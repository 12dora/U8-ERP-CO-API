using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>统一登录页的虚构数据。</summary>
    public sealed partial class Sample
    {
        IList<OidcEntry> IOidcCommands.List()
        {
            Check();
            List<OidcEntry> list = new List<OidcEntry>();
            if (Empty)
            {
                return list;
            }
            list.Add(Provider("app-a", "https://idp.example.com/realms/main", RightsKind.Role));
            list[0].AccountsFrom = AccountsKind.Listed;
            list[0].Accounts = "801,802";
            list.Add(Provider("app-b", "https://login.example.com/00000000-0000-0000-0000-000000000000/v2.0", RightsKind.Scope));
            list[1].AccountsFrom = AccountsKind.Token;
            list.Add(Provider("app-c", "https://old.example.com", RightsKind.Claim));
            list[2].Disabled = true;
            list.Add(Provider("default", "https://sso.example.com", RightsKind.Claim));
            list[3].FromEnvironment = true;
            return list;
        }

        static OidcEntry Provider(string name, string issuer, RightsKind rights)
        {
            return new OidcEntry { Name = name, Issuer = issuer, Audience = "u8co-api", Rights = rights, Read = "u8co.read", Write = "u8co.write" };
        }

        public IList<OidcPreset> Presets()
        {
            return new OidcPreset[]
            {
                new OidcPreset { Name = "通用 OIDC", IssuerPattern = "https://idp.example.com", Start = new OidcEntry { Rights = RightsKind.Scope } },
                new OidcPreset
                {
                    Name = "Keycloak", IssuerPattern = "https://idp.example.com/realms/main", Start = new OidcEntry { Rights = RightsKind.Role, RolesClaim = "realm_access.roles", Read = "u8co-read", Write = "u8co-write" },
                    Hint = "在 Keycloak 中为调用方建立客户端并启用服务账号，把角色分配给服务账号。"
                }
            };
        }

        public string Add(OidcEntry entry)
        {
            Check();
            return null;
        }

        public string Update(OidcEntry before, OidcEntry after)
        {
            Check();
            return null;
        }

        string IOidcCommands.SetDisabled(string name, bool disabled)
        {
            Check();
            return null;
        }

        string IOidcCommands.Delete(string name)
        {
            Check();
            return null;
        }

        public OidcResult Discover(string issuer)
        {
            Check();
            if (Refuse)
            {
                return new OidcResult { Text = "不能连接到提供方。请检查地址和网络。" };
            }
            OidcResult result = new OidcResult { Good = true, Text = "可以连接，配置有效。" };
            result.Add("公钥", "2 个");
            result.Add("签名算法", "RS256、ES256");
            result.Add("令牌地址", "https://idp.example.com/realms/main/protocol/openid-connect/token");
            return result;
        }

        public OidcResult TestToken(string token)
        {
            Check();
            OidcResult result = new OidcResult { Good = !Refuse, Text = Refuse ? "令牌会被拒绝：受众不一致。令牌中为 other-api，应为 u8co-api。" : "令牌可以使用。" };
            result.Add("提供方", "app-a");
            if (!Refuse)
            {
                result.Add("权限", "读写");
                result.Add("账套", "801、802");
                result.Add("有效期至", "2026-01-15 11:45:00");
            }
            result.Add("包含的声明", "aud、azp、exp、iat、iss、realm_access、sub");
            return result;
        }

        /// <summary>读取配置和测试令牌返回失败的结论。</summary>
        public bool Refuse;
    }
}
