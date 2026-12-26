using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 诊断包的脱敏，全部是纯函数。原则：结构化内容只放行列明的字段，不认识的丢弃；
    // 自由文本只留类型和调用栈，其余抹掉地址、路径、账套号、单号和配置里登记的名字。
    internal static class DiagRedact
    {
        const string Hidden = "<已设置>";

        // 审计日志里放行的字段。acc、operator、ip、id、caller、message、detail 和新增字段一律丢弃。
        static readonly string[] LogFields = new string[]
        {
            "ts", "path", "route", "action", "op", "outcome", "duration_ms", "trancount_before", "trancount_after",
            "policy", "dry_run", "event"
        };
        // config.json 里值本身不带现场信息的键。
        static readonly string[] PlainKeys = new string[]
        {
            "auditLogRetentionDays", "auditLogCompressAfterDays", "staWorkers", "readWorkers", "queueCap",
            "authCacheSeconds", "permCacheSeconds", "templateCache", "mobilePush", "licenseRetries",
            "licenseSampleMinutes", "licenseWarnFree", "licenseLeases", "cleanOrphanTasks", "serializeWrites",
            "loginReuse", "wedgedLoginRecycle", "wedgedLoginRestart", "enableReplicatedWrites",
            "allowMixedReturnInvoices", "permCheckOperations", "writePermission", "iaCommandSeconds", "compatIntervalMinutes",
            "compatDailyDb", "compatPatchVendors", "glStateViaService", "glCloseViaService", "glSaveViaService",
            "u8AppServiceSeconds"
        };
        // 名单只给条数。
        static readonly string[] CountKeys = new string[]
        {
            "allowedAccounts", "allowedClients", "testAccounts", "readOnlyAccounts", "permEvaluateOperators",
            "readOnlyExceptions"
        };
        // 这些键下面的文字要从自由文本里抹掉。
        static readonly string[] NamingKeys = new string[]
        {
            "u8Server", "licenseServer", "allowedAccounts", "allowedClients", "testAccounts", "readOnlyAccounts",
            "readOnlyExceptions", "permEvaluateOperators", "accountOps", "taxInvoiceNoFields", "parity",
            "parityProfiles"
        };
        // 健康检查里放行的键（值须是数字、布尔、简单代码或数字数组）。
        static readonly string[] HealthKeys = new string[]
        {
            "ok", "version", "release", "code", "workers", "read_workers", "queued", "read_queued", "running", "signatures",
            "pinning", "worker_queued", "license", "login_reuse", "login_reuse_active", "logins_opened",
            "logins_reused", "logins_closed", "perm_cache_s", "wedged_logins", "recycles_24h", "restarts_24h",
            "replicated_writes"
        };

        static readonly Regex PathValue = new Regex("^(/u8co(/[a-z_][a-z0-9_\\-]{0,40}){0,5})?$");
        static readonly Regex Token = new Regex("^([A-Za-z_][A-Za-z0-9_.\\-]{0,63})?$");
        static readonly Regex Stamp = new Regex("^\\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:\\d\\dZ$");
        static readonly Regex Number = new Regex("^\\d{0,3}$");
        static readonly Regex Stamped = new Regex("^(\\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:\\d\\dZ) (.*)$");
        static readonly Regex Frame = new Regex("^\\s*(at|在) [A-Za-z_<][A-Za-z0-9_.+`<>\\[\\],]*\\(");
        static readonly Regex Thrown = new Regex("^\\s*(?:---> )?([A-Za-z_][A-Za-z0-9_.+`]*(?:Exception|Error))\\b");
        static readonly Regex Password = new Regex("(?i)(Password|Pwd)\\s*=\\s*[^;\\s]*");
        // 中间的目录名可以带空格，最后一段到空白为止。
        static readonly Regex WinPath = new Regex(
            "(?:[A-Za-z]:\\\\|\\\\\\\\)(?:[^\\\\\"'<>|\\r\\n，。；：（）]*\\\\)*[^\\s\\\\\"'<>|，。；：（）]*");
        static readonly Regex Mail = new Regex("[A-Za-z0-9_.+\\-]+@[A-Za-z0-9\\-]+\\.[A-Za-z0-9_.\\-]+");
        static readonly Regex Ip4 = new Regex("(?<![0-9.])\\d{1,3}(\\.\\d{1,3}){3}(?![0-9])");
        static readonly Regex Ip6 = new Regex("(?<![0-9A-Za-z:])[0-9A-Fa-f]{0,4}(:[0-9A-Fa-f]{0,4}){2,7}(%[0-9A-Za-z]+)?");
        static readonly Regex Quoted = new Regex("'[^'\\r\\n]*'|\"[^\"\\r\\n]*\"|“[^”\\r\\n]*”|「[^」\\r\\n]*」");
        static readonly Regex Digits = new Regex("(?<![A-Za-z0-9])\\d{3,}(?![A-Za-z0-9])");

        // 一行审计日志 → 只含放行字段的一行；不是 JSON 对象返回 null。
        public static string LogLine(string line)
        {
            Dictionary<string, object> row = AuditLogFiles.Row(line);
            if (row == null)
            {
                return null;
            }
            Dictionary<string, object> kept = new Dictionary<string, object>();
            foreach (string field in LogFields)
            {
                object value;
                if (row.TryGetValue(field, out value) && SafeValue(field, value))
                {
                    kept[field] = value;
                }
            }
            return new JavaScriptSerializer().Serialize(kept);
        }

        // 请求里带来的文字可能是任意内容，形状不对的丢弃。
        static bool SafeValue(string field, object value)
        {
            string text = value as string;
            if (text == null)
            {
                return value is int || value is long || value is decimal || value is bool;
            }
            return Shape(field).IsMatch(text);
        }

        static Regex Shape(string field)
        {
            if (field == "ts")
            {
                return Stamp;
            }
            if (field == "path" || field == "route")
            {
                return PathValue;
            }
            return field.StartsWith("trancount_", StringComparison.Ordinal) ? Number : Token;
        }

        public static Dictionary<string, object> Config(Dictionary<string, object> map)
        {
            Dictionary<string, object> kept = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (Array.IndexOf(PlainKeys, pair.Key) >= 0)
                {
                    kept[pair.Key] = pair.Value;
                }
                else if (Array.IndexOf(CountKeys, pair.Key) >= 0)
                {
                    ICollection list = pair.Value as ICollection;
                    kept[pair.Key] = list == null ? Hidden : "<" + list.Count + " 项>";
                }
                else if (pair.Key == "listenPrefix")
                {
                    int port = ProbeHost.PortOf(pair.Value as string);
                    kept[pair.Key] = port == 0 ? Hidden : "http://<主机>:" + port + "/u8co/";
                }
                else if (BridgeConfig.KnownKey(pair.Key))
                {
                    kept[pair.Key] = Hidden;
                }
            }
            return kept;
        }

        public static Dictionary<string, object> Health(Dictionary<string, object> map)
        {
            Dictionary<string, object> kept = new Dictionary<string, object>();
            foreach (string key in HealthKeys)
            {
                object value;
                if (map.TryGetValue(key, out value) && HealthValue(value))
                {
                    kept[key] = value;
                }
            }
            return kept;
        }

        static bool HealthValue(object value)
        {
            string text = value as string;
            if (text != null)
            {
                return Regex.IsMatch(text, "^[A-Za-z0-9_.:+\\-]{0,48}$");
            }
            ICollection list = value as ICollection;
            if (list == null)
            {
                return value == null || value is int || value is long || value is decimal || value is bool;
            }
            foreach (object item in list)
            {
                if (!(item is int))
                {
                    return false;
                }
            }
            return true;
        }

        // 要抹掉的名字：配置里的服务器、账套、地址、操作员等，加上调用方给的（计算机名等）。长的在前。
        public static List<string> Names(Dictionary<string, object> config, params string[] extra)
        {
            List<string> names = new List<string>();
            foreach (string item in extra)
            {
                AddName(item, names);
            }
            foreach (string key in NamingKeys)
            {
                object value;
                if (config != null && config.TryGetValue(key, out value))
                {
                    Gather(value, names);
                }
            }
            names.Sort(delegate(string a, string b) { return b.Length - a.Length; });
            return names;
        }

        static void Gather(object value, List<string> names)
        {
            string text = value as string;
            IDictionary map = value as IDictionary;
            IEnumerable list = value as IEnumerable;
            if (text != null)
            {
                AddName(text, names);
            }
            else if (map != null)
            {
                Gather(map.Values, names);
            }
            else if (list != null)
            {
                foreach (object item in list)
                {
                    Gather(item, names);
                }
            }
        }

        static void AddName(string text, List<string> names)
        {
            if (text != null && text.Length >= 2 && !names.Contains(text))
            {
                names.Add(text);
            }
        }

        static string Mask(string text, List<string> names)
        {
            foreach (string name in names)
            {
                text = Regex.Replace(text, "(?<![A-Za-z0-9])" + Regex.Escape(name) + "(?![A-Za-z0-9])", "<名称>",
                    RegexOptions.IgnoreCase);
            }
            return text;
        }

        // 一段配置或启动提示。全角冒号后面是出错的值，整段去掉。
        public static string Text(string text, List<string> names)
        {
            string clean = Password.Replace(text ?? "", "$1=***");
            clean = WinPath.Replace(clean, "<路径>");
            clean = Mail.Replace(clean, "<邮箱>");
            clean = Ip4.Replace(clean, "<地址>");
            clean = Ip6.Replace(clean, new MatchEvaluator(Address));
            clean = Mask(clean, names);
            clean = Quoted.Replace(clean, "<值>");
            int colon = clean.IndexOf('：');
            if (colon >= 0)
            {
                clean = clean.Substring(0, colon) + "：<值>";
            }
            return Digits.Replace(clean, "<数字>");
        }

        // 时间等带冒号的串不是地址，原样保留。
        static string Address(Match m)
        {
            IPAddress ip;
            return IPAddress.TryParse(m.Value, out ip) ? "<地址>" : m.Value;
        }

        // unhandled.log：带时间的行按 Text 处理；异常只留类型和调用栈；其余行（异常消息的续行）丢弃。
        public static string Unhandled(IEnumerable<string> lines, List<string> names)
        {
            StringBuilder kept = new StringBuilder();
            foreach (string line in lines)
            {
                Match stamped = Stamped.Match(line.TrimStart('\uFEFF'));
                Match thrown = Thrown.Match(line);
                if (stamped.Success)
                {
                    kept.Append(stamped.Groups[1].Value).Append(' ').Append(Text(stamped.Groups[2].Value, names)).Append("\r\n");
                }
                else if (Frame.IsMatch(line))
                {
                    kept.Append(WinPath.Replace(line, "<路径>")).Append("\r\n");
                }
                else if (thrown.Success)
                {
                    kept.Append(thrown.Groups[1].Value).Append("\r\n");
                }
            }
            return kept.ToString();
        }

        // 一棵 JSON 树（主机探测、兼容性状态、签名报告）：抹掉名字和路径，去掉人工备注 note。版本号原样。
        public static object Tree(object value, List<string> names)
        {
            string text = value as string;
            if (text != null)
            {
                return Mask(WinPath.Replace(text, "<路径>"), names);
            }
            IDictionary map = value as IDictionary;
            if (map != null)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>();
                foreach (DictionaryEntry pair in map)
                {
                    string key = pair.Key.ToString();
                    if (key != "note")
                    {
                        copy[Mask(WinPath.Replace(key, "<路径>"), names)] = Tree(pair.Value, names);
                    }
                }
                return copy;
            }
            IEnumerable list = value as IEnumerable;
            if (list == null)
            {
                return value;
            }
            List<object> items = new List<object>();
            foreach (object item in list)
            {
                items.Add(Tree(item, names));
            }
            return items;
        }
    }
}
