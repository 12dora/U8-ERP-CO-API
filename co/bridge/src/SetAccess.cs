using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 账套名单、只读名单、来源地址和写入前功能权限检查（writePermission）的新旧值。
    internal sealed class AccessChange
    {
        public static readonly string[] InputKeys = new string[] { "accounts", "read_only_accounts", "clients" };
        public static readonly string[] ConfigKeys = new string[] { "allowedAccounts", "readOnlyAccounts", "allowedClients" };
        public const string ConfirmKey = "make_writable";
        public const string PermissionKey = "write_permission";

        public string[][] Old = new string[3][];
        public string[][] New = new string[3][];
        public string OldPermission;
        public string NewPermission;
        // 由只读变为可写而输入里没有点名确认的账套。
        public List<string> Unconfirmed = new List<string>();

        // 纯函数。输入里省略的键沿用原值；名单里每一项的格式由服务启动的解析器校验。
        public static AccessChange Plan(Dictionary<string, object> current, Dictionary<string, object> input)
        {
            foreach (string key in input.Keys)
            {
                if (key != ConfirmKey && key != PermissionKey && Array.IndexOf(InputKeys, key) < 0)
                {
                    throw new AdminRefusal("bad_input", "输入含未知字段 " + key);
                }
            }
            AccessChange change = new AccessChange();
            for (int i = 0; i < InputKeys.Length; i++)
            {
                change.Old[i] = Strings(current, ConfigKeys[i], "config_invalid");
                change.New[i] = input.ContainsKey(InputKeys[i]) ? Strings(input, InputKeys[i], "bad_input") : change.Old[i];
            }
            change.OldPermission = Permission(current, WritePermGate.ConfigKey, "config_invalid");
            change.NewPermission = input.ContainsKey(PermissionKey) ? Permission(input, PermissionKey, "bad_input") : change.OldPermission;
            change.FindUnconfirmed(input.ContainsKey(ConfirmKey) ? Strings(input, ConfirmKey, "bad_input") : new string[0]);
            return change;
        }

        static string Permission(Dictionary<string, object> map, string key, string code)
        {
            try
            {
                return WritePermGate.ModeOf(map, key);
            }
            catch (InvalidOperationException ex)
            {
                throw new AdminRefusal(code, ex.Message);
            }
        }

        static string[] Strings(Dictionary<string, object> map, string key, string code)
        {
            try
            {
                return BridgeConfig.OptionalList(map, key);
            }
            catch (InvalidOperationException ex)
            {
                throw new AdminRefusal(code, ex.Message);
            }
        }

        void FindUnconfirmed(string[] confirmed)
        {
            foreach (string acc in Old[1])
            {
                bool writable = Array.IndexOf(New[0], acc) >= 0 && Array.IndexOf(New[1], acc) < 0;
                if (writable && Array.IndexOf(confirmed, acc) < 0 && !Unconfirmed.Contains(acc))
                {
                    Unconfirmed.Add(acc);
                }
            }
        }

        // 与原值不同的设置：配置键 → 新的 JSON 值。
        public List<KeyValuePair<string, string>> Edits()
        {
            List<KeyValuePair<string, string>> edits = new List<KeyValuePair<string, string>>();
            JavaScriptSerializer json = new JavaScriptSerializer();
            for (int i = 0; i < ConfigKeys.Length; i++)
            {
                if (json.Serialize(Old[i]) != json.Serialize(New[i]))
                {
                    edits.Add(new KeyValuePair<string, string>(ConfigKeys[i], json.Serialize(New[i])));
                }
            }
            if (OldPermission != NewPermission)
            {
                edits.Add(new KeyValuePair<string, string>(WritePermGate.ConfigKey, json.Serialize(NewPermission)));
            }
            return edits;
        }

        public static Dictionary<string, object> View(string[][] lists, string permission)
        {
            Dictionary<string, object> view = new Dictionary<string, object>();
            for (int i = 0; i < InputKeys.Length; i++)
            {
                view[InputKeys[i]] = lists[i];
            }
            view[PermissionKey] = permission;
            return view;
        }
    }

    // --set-access：改 config.json 里的三个名单和 writePermission，其余内容逐字保留。不动防火墙和服务。
    internal static class SetAccess
    {
        public static AdminResult Run(BridgeArgs opts)
        {
            AdminRoot.Require(opts);
            Dictionary<string, object> current = AdminRoot.ReadConfig();
            Dictionary<string, object> input = AdminRoot.JsonObject(AdminRoot.ReadInput(), "bad_input", "标准输入");
            AccessChange change = AccessChange.Plan(current, input);
            if (change.Unconfirmed.Count > 0)
            {
                return Confirm(change.Unconfirmed);
            }
            bool bom;
            string text = ConfigText(out bom);
            List<KeyValuePair<string, string>> edits = change.Edits();
            string updated = Splice(text, edits);
            List<string> warnings = new List<string>();
            BridgeConfig cfg = Validate(AdminRoot.JsonObject(updated, "write_failed", "改写后的 config.json"), current, warnings);
            if (edits.Count > 0)
            {
                AdminFile.Replace(Paths.ConfigFile, updated, bom, null);
                Audit(cfg, change);
            }
            return Report(change, edits.Count > 0, warnings);
        }

        static string ConfigText(out bool bom)
        {
            byte[] bytes = File.ReadAllBytes(Paths.ConfigFile);
            bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            return Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        }

        // config.json 按服务启动的解析器读出（不认识的键忽略）。
        internal static BridgeConfig Current(Dictionary<string, object> map)
        {
            try
            {
                return BridgeConfig.Parse(KnownOnly(map, new List<string>()));
            }
            catch (InvalidOperationException ex)
            {
                throw new AdminRefusal("config_invalid", ex.Message);
            }
        }

        // config.json 换掉一个顶层键后的全文（已过校验），其余字符原样保留。
        internal static string Edited(Dictionary<string, object> map, string key, string value, out bool bom)
        {
            string updated = Splice(ConfigText(out bom),
                new KeyValuePair<string, string>[] { new KeyValuePair<string, string>(key, value) });
            Validate(AdminRoot.JsonObject(updated, "write_failed", "改写后的 config.json"), map, new List<string>());
            return updated;
        }

        static string Splice(string text, IList<KeyValuePair<string, string>> edits)
        {
            try
            {
                return JsonSplice.Set(text, edits);
            }
            catch (FormatException)
            {
                throw new AdminRefusal("config_invalid", "config.json 不是标准 JSON（键和字符串须用双引号，不能有注释），请先改正");
            }
        }

        static AdminResult Confirm(List<string> accounts)
        {
            AdminResult result = AdminResult.Fail(AdminCli.Negative, "confirm_writable",
                "账套 " + string.Join("、", accounts.ToArray()) + " 原为只读，改后可写；须在 " + AccessChange.ConfirmKey + " 里列出");
            result.Body["accounts"] = accounts;
            return result;
        }

        // 用服务启动的解析器校验。解析器不认识的键服务本来就拒绝启动：保留原样，给出提示。
        static BridgeConfig Validate(Dictionary<string, object> updated, Dictionary<string, object> current, List<string> warnings)
        {
            try
            {
                BridgeConfig cfg = BridgeConfig.Parse(KnownOnly(updated, warnings));
                warnings.AddRange(ConfigRules.Warnings(cfg));
                return cfg;
            }
            catch (InvalidOperationException ex)
            {
                // 原文件本来就过不了校验时，问题不在输入。
                throw new AdminRefusal(Parses(current) ? "bad_input" : "config_invalid", ex.Message);
            }
        }

        static bool Parses(Dictionary<string, object> map)
        {
            try
            {
                BridgeConfig.Parse(KnownOnly(map, new List<string>()));
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        static Dictionary<string, object> KnownOnly(Dictionary<string, object> map, List<string> warnings)
        {
            Dictionary<string, object> known = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (BridgeConfig.KnownKey(pair.Key))
                {
                    known[pair.Key] = pair.Value;
                }
                else
                {
                    warnings.Add("config.json 含未知字段 " + pair.Key + "：服务启动会拒绝");
                }
            }
            return known;
        }

        static void Audit(BridgeConfig cfg, AccessChange change)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["old"] = AccessChange.View(change.Old, change.OldPermission);
            fields["new"] = AccessChange.View(change.New, change.NewPermission);
            AuditEvent.SetDir(cfg.AuditLog);
            AuditEvent.Write("access_changed", fields);
        }

        static AdminResult Report(AccessChange change, bool changed, List<string> warnings)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["changed"] = changed;
            body["old"] = AccessChange.View(change.Old, change.OldPermission);
            body["new"] = AccessChange.View(change.New, change.NewPermission);
            body["warnings"] = warnings;
            StringBuilder text = new StringBuilder(changed ? "已写入 config.json，重启服务后生效" : "设置没有变化，未写文件");
            for (int i = 0; i < AccessChange.InputKeys.Length; i++)
            {
                text.Append("\r\n").Append(AccessChange.ConfigKeys[i]).Append(": ")
                    .Append(string.Join(",", change.Old[i])).Append(" -> ").Append(string.Join(",", change.New[i]));
            }
            text.Append("\r\n").Append(WritePermGate.ConfigKey).Append(": ").Append(change.OldPermission).Append(" -> ").Append(change.NewPermission);
            foreach (string warning in warnings)
            {
                text.Append("\r\n警告: ").Append(warning);
            }
            return AdminResult.Done(body, text.ToString());
        }
    }
}
