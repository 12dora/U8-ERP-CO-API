using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace U8CoManager
{
    /// <summary>身份提供方与 oidc 命令的 JSON 互换，纯函数。取值是否正确由命令判断。</summary>
    public static class OidcJson
    {
        static readonly string[] Kinds = new string[] { "scope", "role", "claim" };

        public static OidcEntry Entry(JsonMap map)
        {
            JsonMap operators = map.Map("operators");
            OidcEntry entry = new OidcEntry
            {
                Name = map.Text("name"), FromEnvironment = map.Text("source") == "env", Disabled = map.Flag("disabled"),
                Issuer = map.Text("issuer"), Audience = map.Text("audience"), KeysUrl = map.Text("jwks_url"), Algorithms = Join(map.List("algorithms")),
                RolesClaim = map.Text("roles_claim"), Accounts = Join(map.List("accounts")), AccountsClaim = map.Text("accounts_claim"),
                AllowOperators = operators == null ? null : Join(operators.List("allow")), DenyOperators = operators == null ? null : Join(operators.List("deny")),
                Stats = map.Flag("stats"), PermEvaluate = map.Flag("perm_evaluate"), AccountOps = map.Flag("account_ops"), OnBehalf = map.Flag("on_behalf_header")
            };
            entry.Rights = Kind(map);
            string kind = Kinds[(int)entry.Rights];
            entry.Read = map.Text("read_" + kind);
            entry.Write = map.Text("write_" + kind);
            entry.Mgmt = map.Text("mgmt_" + kind);
            entry.AccountsFrom = Clean(entry.AccountsClaim) != null ? AccountsKind.Token : Clean(entry.Accounts) != null ? AccountsKind.Listed : AccountsKind.All;
            return entry;
        }

        // 声明总有缺省名称，所以先看角色和令牌范围。
        static RightsKind Kind(JsonMap map)
        {
            foreach (RightsKind kind in new RightsKind[] { RightsKind.Role, RightsKind.Scope })
            {
                string name = Kinds[(int)kind];
                if (Clean(map.Text("read_" + name) + map.Text("write_" + name) + map.Text("mgmt_" + name)) != null)
                {
                    return kind;
                }
            }
            return RightsKind.Claim;
        }

        static string Join(string[] items)
        {
            return items == null ? null : string.Join(",", items);
        }

        static string Clean(string text)
        {
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        static object List(string text)
        {
            string[] items = Texts.Split(text);
            return items.Length == 0 ? null : items;
        }

        // 界面管理的全部字段；没有值的为 null。
        static Dictionary<string, object> Fields(OidcEntry entry)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["name"] = Clean(entry.Name);
            fields["issuer"] = Clean(entry.Issuer);
            fields["audience"] = Clean(entry.Audience);
            for (int i = 0; i < Kinds.Length; i++)
            {
                bool used = i == (int)entry.Rights;
                fields["read_" + Kinds[i]] = used ? Clean(entry.Read) : null;
                fields["write_" + Kinds[i]] = used ? Clean(entry.Write) : null;
                fields["mgmt_" + Kinds[i]] = used ? Clean(entry.Mgmt) : null;
            }
            fields["roles_claim"] = entry.Rights == RightsKind.Role ? Clean(entry.RolesClaim) : null;
            fields["accounts"] = entry.AccountsFrom == AccountsKind.Listed ? (object)Texts.Split(entry.Accounts) : null;
            fields["accounts_claim"] = entry.AccountsFrom == AccountsKind.Token ? Clean(entry.AccountsClaim) ?? "" : null;
            fields["jwks_url"] = Clean(entry.KeysUrl);
            fields["algorithms"] = List(entry.Algorithms);
            fields["operators"] = Operators(entry);
            fields["stats"] = Flag(entry.Stats);
            fields["perm_evaluate"] = Flag(entry.PermEvaluate);
            fields["account_ops"] = Flag(entry.AccountOps);
            fields["on_behalf_header"] = Flag(entry.OnBehalf);
            return fields;
        }

        static object Flag(bool on)
        {
            return on ? (object)true : null;
        }

        static object Operators(OidcEntry entry)
        {
            string[] allow = Texts.Split(entry.AllowOperators);
            string[] deny = Texts.Split(entry.DenyOperators);
            if (allow.Length + deny.Length == 0)
            {
                return null;
            }
            Dictionary<string, object> rule = new Dictionary<string, object>();
            rule["allow"] = allow;
            rule["deny"] = deny;
            return rule;
        }

        /// <summary>新增：只写有值的字段，其余由命令取缺省。</summary>
        public static string New(OidcEntry entry)
        {
            Dictionary<string, object> given = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> field in Fields(entry))
            {
                if (field.Value != null)
                {
                    given[field.Key] = field.Value;
                }
            }
            return new JavaScriptSerializer().Serialize(given);
        }

        /// <summary>修改：只写变了的字段，null 表示去掉。界面不显示的设置因此保持不变。</summary>
        public static string Changes(OidcEntry before, OidcEntry after)
        {
            JavaScriptSerializer writer = new JavaScriptSerializer();
            Dictionary<string, object> old = Fields(before);
            Dictionary<string, object> changed = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> field in Fields(after))
            {
                if (writer.Serialize(field.Value) != writer.Serialize(old[field.Key]))
                {
                    changed[field.Key] = field.Value;
                }
            }
            return writer.Serialize(changed);
        }

        public static OidcPreset Preset(JsonMap map)
        {
            string[] hint = map.List("hint");
            return new OidcPreset
            {
                Name = map.Text("name"), IssuerPattern = map.Text("issuer"), AudiencePattern = map.Text("audience"),
                Hint = hint == null ? null : string.Join("\n", hint), Start = Start(map)
            };
        }

        // rights 决定来源；字段里没有对应名称时也按它显示。
        static OidcEntry Start(JsonMap map)
        {
            JsonMap fields = map.Map("fields");
            OidcEntry entry = fields == null ? new OidcEntry() : Entry(fields);
            string rights = map.Text("rights");
            entry.Rights = rights == "roles" ? RightsKind.Role : rights == "claim" ? RightsKind.Claim : RightsKind.Scope;
            return entry;
        }

        public static OidcResult Discovery(JsonMap map)
        {
            JsonMap provider = map.Map("provider");
            if (!map.Flag("ok") || provider == null)
            {
                return Refused(map);
            }
            OidcResult result = new OidcResult { Good = true, Text = "可以连接，配置有效。", Issuer = provider.Text("issuer") };
            result.Add("公钥", provider.Text("key_count") + " 个");
            result.Add("签名算法", string.Join(Texts.Separator, provider.List("algorithms") ?? new string[0]));
            result.Add("令牌地址", provider.Text("token_endpoint"));
            return result;
        }

        public static OidcResult Token(JsonMap map)
        {
            JsonMap found = map.Map("result");
            if (!map.Flag("ok") || found == null)
            {
                return Refused(map);
            }
            OidcResult result = new OidcResult { Good = true, Text = "令牌可以使用。" };
            result.Add("提供方", found.Text("entry"));
            result.Add("权限", Texts.Rights(new KeyInfo { Read = found.Flag("read"), Write = found.Flag("write"), Mgmt = found.Flag("mgmt") }));
            string[] accounts = found.List("accounts");
            result.Add("账套", accounts != null && accounts.Length == 0 ? "没有可用的账套" : Texts.Accounts(accounts));
            JsonMap operators = found.Map("operators");
            result.Add("限定操作员", operators == null ? null : string.Join(Texts.Separator, operators.List("allow") ?? new string[0]));
            DateTime? until = found.Time("valid_until");
            result.Add("有效期至", until == null ? null : until.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            Claims(result, map.Map("claims"));
            return result;
        }

        static OidcResult Refused(JsonMap map)
        {
            JsonMap error = map.Map("error");
            OidcResult result = new OidcResult { Text = error == null ? "没有返回结果。" : error.Text("message") };
            if (error != null)
            {
                result.Add("提供方", error.Text("entry"));
                Claims(result, error.Map("claims"));
            }
            return result;
        }

        static void Claims(OidcResult result, JsonMap claims)
        {
            string[] names = claims == null ? null : claims.List("names");
            result.Add("包含的声明", names == null ? null : string.Join(Texts.Separator, names));
        }
    }
}
