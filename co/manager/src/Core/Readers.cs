using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8CoManager
{
    /// <summary>把命令输出换成界面用的数据，纯函数。</summary>
    public static class Readers
    {
        // 只对安装前有意义的检查：装好以后端口本来就被本服务占用。
        static readonly HashSet<string> InstallOnly = new HashSet<string> { "port", "existing" };

        static readonly Dictionary<string, string> HostNames = new Dictionary<string, string>
        {
            { "windows", "操作系统" }, { "os64", "系统位数" }, { "dotnet", ".NET Framework" }, { "powershell", "PowerShell" },
            { "u8_home", "U8 安装目录" }, { "u8_version", "U8 版本" }, { "u8_server", "U8 应用服务器" }, { "u8_app_service", "U8 应用服务" },
            { "license_server", "加密服务器" }, { "u8_products", "U8 产品与补丁" }, { "signatures", "U8 组件" }
        };

        public static KeyInfo Key(JsonMap map)
        {
            JsonMap operators = map.Map("operators");
            return new KeyInfo
            {
                Id = map.Text("id"), Name = map.Text("name"), State = map.Text("state"),
                Read = map.Flag("read"), Write = map.Flag("write"), Mgmt = map.Flag("mgmt"),
                Accounts = map.List("accounts"), AllowedIps = map.List("allowed_ips"),
                AllowOperators = operators == null ? null : operators.List("allow"),
                ExpiresAt = map.Time("expires_at"), CreatedAt = map.Time("created_at"),
                UsageKnown = map.Keys.Contains("last_used_at"), LastUsedAt = map.Time("last_used_at")
            };
        }

        public static ErrorReport Errors(JsonMap map)
        {
            JsonMap start = map.Map("start_error");
            ErrorReport report = new ErrorReport { StartError = start == null ? null : start.Text("message") };
            foreach (JsonMap item in map.Maps("errors"))
            {
                DateTime? time = item.Time("ts");
                report.Items.Add(new ErrorEntry
                {
                    Time = time == null ? item.Text("ts") : time.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    Code = item.Text("outcome"), Path = item.Text("path"), Account = item.Text("acc"), Operator = item.Text("operator")
                });
            }
            return report;
        }

        public static List<CheckItem> Host(JsonMap map)
        {
            List<CheckItem> items = new List<CheckItem>();
            foreach (JsonMap check in map.Maps("checks"))
            {
                string id = check.Text("id") ?? "";
                if (!InstallOnly.Contains(id))
                {
                    string name;
                    items.Add(new CheckItem(HostNames.TryGetValue(id, out name) ? name : id, HostLevel(check.Text("state")), check.Text("text")));
                }
            }
            return items;
        }

        static Level HostLevel(string state)
        {
            return state == "ok" ? Level.Good : state == "fail" ? Level.Bad : Level.Warn;
        }

        /// <summary>--check-signatures 的结果：全部匹配为一条，否则每个有问题的功能一条。</summary>
        public static List<CheckItem> Components(JsonMap map)
        {
            List<CheckItem> items = new List<CheckItem>();
            JsonMap features = map.Map("features");
            foreach (string name in features == null ? (ICollection<string>)new string[0] : features.Keys)
            {
                JsonMap feature = features.Map(name);
                string status = feature.Text("status");
                if (status != "ok")
                {
                    int routes = (feature.List("routes") ?? new string[0]).Length;
                    string text = (status == "unknown" ? "未找到组件信息" : "组件与接口程序不匹配") + "，涉及 " + routes + " 个接口";
                    items.Add(new CheckItem(feature.Text("title") ?? name, status == "unknown" ? Level.Warn : Level.Bad, text));
                }
            }
            if (items.Count > 0)
            {
                return items;
            }
            bool good = map.Text("summary") == "ok";
            items.Add(new CheckItem("组件接口", good ? Level.Good : Level.Warn, good ? "全部匹配" : "未找到组件信息。请确认本机已安装 U8。"));
            return items;
        }

        public static void AddAccounts(AccessSettings settings, string[] accounts, string[] readOnly)
        {
            HashSet<string> closed = new HashSet<string>(readOnly ?? new string[0]);
            foreach (string account in accounts ?? new string[0])
            {
                settings.Accounts.Add(new AccountAccess { Account = account, ReadOnly = closed.Contains(account) });
            }
        }

        /// <summary>把监听前缀 http://+:18089/u8co/ 换成能从其他计算机访问的地址。</summary>
        public static string PublicAddress(string prefix, string machine)
        {
            return (prefix ?? "").Replace("://+", "://" + machine).Replace("://*", "://" + machine).Replace("://0.0.0.0", "://" + machine).TrimEnd('/');
        }

        /// <summary>具体的主机名原样返回；通配符、IP 地址、localhost 和其他文字返回 null。</summary>
        public static string HostName(string name)
        {
            return Uri.CheckHostName(name ?? "") == UriHostNameType.Dns && !string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase) ? name : null;
        }

        /// <summary>防火墙规则的来源地址：去掉单机地址后面的掩码；不限来源时返回空清单。</summary>
        public static List<string> FirewallClients(string remote)
        {
            List<string> found = new List<string>();
            foreach (string item in Texts.Split(remote))
            {
                if (item != "*")
                {
                    found.Add(item.Replace("/255.255.255.255", "").Replace("/32", ""));
                }
            }
            return found;
        }
    }
}
